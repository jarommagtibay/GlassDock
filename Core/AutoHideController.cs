using System.Windows.Threading;
using GlassDock.Models;

namespace GlassDock.Core;

/// <summary>
/// Intelligent macOS-style dock auto-hide controller.
/// Slides the dock away when a visible window overlaps the dock zone and reveals it
/// when the cursor touches the screen edge. Runs a lightweight 120ms timer ONLY when
/// AutoHide is enabled (completely stopped = 0% CPU when disabled).
/// </summary>
internal sealed class AutoHideController : IDisposable
{
    private const int EdgeTriggerPx = 4;
    private const int RevealDelayTicks = 1;

    private readonly DispatcherTimer _timer;
    private readonly Func<NativeMethods.RECT> _getDockRectPx;
    private readonly Func<NativeMethods.RECT> _getMonitorBoundsPx;
    private readonly Func<DockPosition> _getDockPosition;
    private readonly Func<bool> _isPointerOverDock;
    private readonly Func<bool> _hasActivePopup;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;

    private bool _enabled;
    private bool _isSuspended;
    private bool _isHidden;
    private int _hideDelayTicks = 4;
    private int _hideGraceCounter;
    private int _revealCounter;
    private bool _disposed;

    public bool IsHidden => _isHidden;

    public event EventHandler<bool>? HiddenStateChanged;

    public AutoHideController(
        Dispatcher dispatcher,
        Func<NativeMethods.RECT> getDockRectPx,
        Func<NativeMethods.RECT> getMonitorBoundsPx,
        Func<DockPosition> getDockPosition,
        Func<bool> isPointerOverDock,
        Func<bool> hasActivePopup)
    {
        _getDockRectPx = getDockRectPx;
        _getMonitorBoundsPx = getMonitorBoundsPx;
        _getDockPosition = getDockPosition;
        _isPointerOverDock = isPointerOverDock;
        _hasActivePopup = hasActivePopup;

        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _timer.Tick += OnTick;
    }

    public void SetEnabled(bool enabled, double hideDelaySeconds = 0.45)
    {
        if (_disposed) return;

        _enabled = enabled;
        _hideDelayTicks = Math.Max(1, (int)Math.Round(Math.Clamp(hideDelaySeconds, 0.0, 1.0) / 0.12));
        _hideGraceCounter = 0;
        _revealCounter = 0;

        if (enabled && !_isSuspended)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            if (!enabled) SetHiddenState(false);
        }
    }

    public void SetSuspended(bool suspended)
    {
        if (_disposed || _isSuspended == suspended) return;
        _isSuspended = suspended;
        if (suspended)
        {
            _timer.Stop();
        }
        else if (_enabled)
        {
            _timer.Start();
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || !_enabled) return;

        try
        {
            // Keep dock visible whenever a popup/context menu is open or cursor is on the dock
            if (_hasActivePopup() || _isPointerOverDock())
            {
                _hideGraceCounter = 0;
                SetHiddenState(false);
                return;
            }

            if (NativeMethods.GetCursorPos(out var cursor))
            {
                var mon = _getMonitorBoundsPx();
                var pos = _getDockPosition();

                bool atEdge = pos switch
                {
                    DockPosition.Left => cursor.X >= mon.Left && cursor.X <= mon.Left + EdgeTriggerPx && cursor.Y >= mon.Top && cursor.Y <= mon.Bottom,
                    DockPosition.Right => cursor.X < mon.Right && cursor.X >= mon.Right - EdgeTriggerPx && cursor.Y >= mon.Top && cursor.Y <= mon.Bottom,
                    _ => cursor.Y < mon.Bottom && cursor.Y >= mon.Bottom - EdgeTriggerPx && cursor.X >= mon.Left && cursor.X <= mon.Right
                };

                if (atEdge)
                {
                    _hideGraceCounter = 0;
                    _revealCounter++;
                    if (_revealCounter >= RevealDelayTicks)
                    {
                        SetHiddenState(false);
                    }
                    return;
                }
            }

            _revealCounter = 0;

            // Check if any visible foreground/top-level app window overlaps the dock's screen zone
            bool overlapped = IsDockOverlappedByWindow(_getDockRectPx());
            if (overlapped)
            {
                _hideGraceCounter++;
                if (_hideGraceCounter >= _hideDelayTicks)
                {
                    SetHiddenState(true);
                }
            }
            else
            {
                _hideGraceCounter = 0;
                SetHiddenState(false);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Error in AutoHideController tick.", ex);
        }
    }

    private bool IsDockOverlappedByWindow(NativeMethods.RECT dockRect)
    {
        if (dockRect.Width <= 0 || dockRect.Height <= 0) return false;

        bool overlapped = false;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == _ownProcessId) return true;

            long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) return true;

            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
                && cloaked != 0)
            {
                return true;
            }

            if (NativeMethods.GetWindowTextLength(hwnd) <= 0) return true;

            if (NativeMethods.GetWindowRect(hwnd, out var wr))
            {
                // Ignore desktop/fullscreen shell backgrounds like Progman/WorkerW
                bool intersects = wr.Left < dockRect.Right
                               && wr.Right > dockRect.Left
                               && wr.Top < dockRect.Bottom
                               && wr.Bottom > dockRect.Top;

                if (intersects)
                {
                    var className = new System.Text.StringBuilder(64);
                    _ = NativeMethods.GetClassName(hwnd, className, className.Capacity);
                    string cls = className.ToString();
                    if (!cls.Equals("Progman", StringComparison.OrdinalIgnoreCase)
                        && !cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase)
                        && !cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
                        && !cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                    {
                        overlapped = true;
                        return false;
                    }
                }
            }

            return true;
        }, IntPtr.Zero);

        return overlapped;
    }

    private void SetHiddenState(bool hidden)
    {
        if (_isHidden == hidden) return;
        _isHidden = hidden;
        HiddenStateChanged?.Invoke(this, hidden);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
