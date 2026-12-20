using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GlassDock.Core;

/// <summary>
/// Fullscreen / Lock / Display-Off suspend monitor.
/// Detects:
/// 1. SHQueryUserNotificationState (D3D fullscreen game, busy, presentation mode, away)
/// 2. Foreground borderless-fullscreen window matching its monitor bounds
/// 3. Windows Session Lock / Unlock (SystemEvents.SessionSwitch)
/// 4. Monitor Display Off / On (WM_POWERBROADCAST / GUID_CONSOLE_DISPLAY_STATE)
/// When suspended, GlassDock pauses backdrop capture, animations, and widget/rescan timers (~0% CPU).
/// </summary>
internal sealed class SuspendMonitorService : IDisposable
{
    private static readonly HashSet<string> ShellFullscreenExclusions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow"
    };

    private readonly DispatcherTimer _pollTimer;
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private IntPtr _powerNotifyHandle;
    private bool _sessionLocked;
    private bool _displayOff;
    private bool _isSuspended;
    private bool _isFullscreenSuspended;
    private string _suspendReason = string.Empty;
    private bool _disposed;

    public bool IsSuspended => _isSuspended;
    public bool IsFullscreenSuspended => _isFullscreenSuspended;
    public string SuspendReason => _suspendReason;

    public event Action<bool, bool, string>? SuspendedChanged;

    public SuspendMonitorService(Dispatcher dispatcher)
    {
        _pollTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(2500)
        };
        _pollTimer.Tick += (_, _) => EvaluateNow();
    }

    public void Start(IntPtr ownerHwnd)
    {
        if (_disposed) return;

        SystemEvents.SessionSwitch += OnSessionSwitch;

        if (ownerHwnd != IntPtr.Zero && _powerNotifyHandle == IntPtr.Zero)
        {
            try
            {
                Guid displayGuid = NativeMethods.GUID_CONSOLE_DISPLAY_STATE;
                _powerNotifyHandle = NativeMethods.RegisterPowerSettingNotification(ownerHwnd, ref displayGuid, 0);
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not register display power notification: {ex.Message}");
            }
        }

        _pollTimer.Start();
        EvaluateNow();
    }

    public void HandlePowerBroadcast(IntPtr wParam, IntPtr lParam)
    {
        if (_disposed || wParam.ToInt32() != NativeMethods.PBT_POWERSETTINGCHANGE || lParam == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var setting = Marshal.PtrToStructure<NativeMethods.POWERBROADCAST_SETTING>(lParam);
            if (setting.PowerSetting == NativeMethods.GUID_CONSOLE_DISPLAY_STATE)
            {
                // Data == 0: Display off, 1: Display on, 2: Display dimmed
                bool off = setting.Data == 0;
                if (_displayOff != off)
                {
                    _displayOff = off;
                    EvaluateNow();
                }
            }
        }
        catch
        {
            // Ignore malformed power broadcast
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (_disposed) return;

        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            _sessionLocked = true;
            EvaluateNow();
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _sessionLocked = false;
            EvaluateNow();
        }
    }

    public void EvaluateNow()
    {
        if (_disposed) return;

        var (reason, isFullscreen) = GetActiveSuspendReason();
        bool shouldSuspend = reason is not null;

        if (shouldSuspend != _isSuspended
            || isFullscreen != _isFullscreenSuspended
            || (shouldSuspend && reason != _suspendReason))
        {
            _isSuspended = shouldSuspend;
            _isFullscreenSuspended = shouldSuspend && isFullscreen;
            _suspendReason = reason ?? string.Empty;
            SuspendedChanged?.Invoke(_isSuspended, _isFullscreenSuspended, _suspendReason);
        }
    }

    private (string? Reason, bool IsFullscreen) GetActiveSuspendReason()
    {
        if (_sessionLocked) return ("Session locked", false);
        if (_displayOff) return ("Display off", false);

        try
        {
            if (NativeMethods.SHQueryUserNotificationState(out var state) == 0)
            {
                switch (state)
                {
                    case NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN:
                        return ("D3D fullscreen game", true);
                    case NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY:
                        return ("Fullscreen app (QUNS_BUSY)", true);
                    case NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE:
                        return ("Presentation mode", true);
                    case NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_NOT_PRESENT:
                        return ("User not present", false);
                }
            }
        }
        catch
        {
            // Fall through to foreground rect check
        }

        if (IsForegroundWindowFullscreen())
        {
            return ("Foreground fullscreen window", true);
        }

        return (null, false);
    }

    private bool IsForegroundWindowFullscreen()
    {
        try
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || !NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg))
            {
                return false;
            }

            NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == _ownPid) return false;

            var sb = new StringBuilder(64);
            NativeMethods.GetClassName(fg, sb, sb.Capacity);
            string cls = sb.ToString();
            if (string.IsNullOrWhiteSpace(cls) || ShellFullscreenExclusions.Contains(cls))
            {
                return false;
            }

            if (!NativeMethods.GetWindowRect(fg, out var rect)) return false;
            if (rect.Width <= 0 || rect.Height <= 0) return false;

            IntPtr hMon = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (hMon == IntPtr.Zero) return false;

            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (!NativeMethods.GetMonitorInfo(hMon, ref info)) return false;

            var mon = info.rcMonitor;

            // Normal maximized desktop windows have an 8px invisible frame extending outside rcMonitor
            // AND carry WS_CAPTION. True borderless fullscreen games/videos match rcMonitor without WS_CAPTION.
            long style = NativeMethods.GetWindowLongPtr(fg, NativeMethods.GWL_STYLE).ToInt64();
            const long WS_CAPTION = 0x00C00000L;
            bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
            if (hasCaption)
            {
                return false;
            }

            return rect.Left <= mon.Left + 1
                && rect.Top <= mon.Top + 1
                && rect.Right >= mon.Right - 1
                && rect.Bottom >= mon.Bottom - 1;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;

        if (_powerNotifyHandle != IntPtr.Zero)
        {
            try { NativeMethods.UnregisterPowerSettingNotification(_powerNotifyHandle); } catch { }
            _powerNotifyHandle = IntPtr.Zero;
        }
    }
}
