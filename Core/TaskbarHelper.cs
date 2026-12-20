using System.IO;
using System.Text;

namespace GlassDock.Core;

/// <summary>
/// Crash-safe, event-driven controller for hiding and restoring the native Windows taskbar
/// across primary (Shell_TrayWnd) and secondary (Shell_SecondaryTrayWnd) monitors.
/// - Uses SetWinEventHook(EVENT_OBJECT_SHOW) to re-hide if Explorer re-shows the taskbar (zero polling).
/// - Handles TaskbarCreated (Explorer restart), display, and DPI changes cleanly.
/// - RestoreAllTaskbars() is idempotent and safe to invoke from exit/crash/session-end handlers.
/// - Also provides Windows shell keyboard shortcuts for Start, Search, Task View, Notification Center, and Show Desktop.
/// </summary>
public static class TaskbarHelper
{
    private static readonly object SyncRoot = new();
    private static readonly string Marker = Path.Combine(Logger.AppDataDirectory, "taskbar-hidden");
    private static bool _shouldStayHidden;
    private static bool _isHiddenByUs;
    private static IntPtr _showEventHook;
    private static NativeMethods.WinEventDelegate? _showEventDelegate;

    public static bool IsHiddenByUs
    {
        get
        {
            lock (SyncRoot) return _isHiddenByUs;
        }
    }

    public static void SetTaskbarHidden(bool hide)
    {
        if (hide)
        {
            HideAllTaskbars();
        }
        else
        {
            RestoreAllTaskbars();
        }
    }

    public static void HideAllTaskbars()
    {
        lock (SyncRoot)
        {
            _shouldStayHidden = true;
            EnsureTaskbarShowWatcherLocked();
            HideVisibleTaskbarsLocked();
        }
    }

    /// <summary>
    /// Called when Explorer restarts ("TaskbarCreated") or display/DPI changes.
    /// Re-hides the native taskbar immediately if replacement is active.
    /// </summary>
    public static void ReapplyIfHidden()
    {
        lock (SyncRoot)
        {
            if (!_shouldStayHidden) return;
            EnsureTaskbarShowWatcherLocked();
            HideVisibleTaskbarsLocked();
        }
    }

    public static void RestoreAllTaskbars(bool force = false)
    {
        lock (SyncRoot)
        {
            _shouldStayHidden = false;
            RemoveTaskbarShowWatcherLocked();

            bool hadMarker = File.Exists(Marker);
            if (!force && !_isHiddenByUs && !hadMarker) return;

            try
            {
                var handles = FindAllTaskbarHandles();
                foreach (var hwnd in handles)
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
                }

                if (hadMarker)
                {
                    try { File.Delete(Marker); } catch { }
                }

                _isHiddenByUs = false;
                Logger.Info("Native Windows taskbar restored.");
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to restore Windows taskbar.", ex);
            }
        }
    }

    private static void HideVisibleTaskbarsLocked()
    {
        try
        {
            Directory.CreateDirectory(Logger.AppDataDirectory);
            var targets = FindAllTaskbarHandles().Where(NativeMethods.IsWindowVisible).ToList();
            if (targets.Count == 0)
            {
                if (_isHiddenByUs && !File.Exists(Marker))
                {
                    File.WriteAllText(Marker, "GlassDock");
                }
                return;
            }

            File.WriteAllText(Marker, "GlassDock");
            foreach (var hwnd in targets)
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
            }

            _isHiddenByUs = true;
            Logger.Info($"Native Windows taskbar hidden ({targets.Count} bar(s)).");
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to hide Windows taskbar.", ex);
        }
    }

    private static void EnsureTaskbarShowWatcherLocked()
    {
        if (_showEventHook != IntPtr.Zero) return;
        try
        {
            _showEventDelegate = OnWinEventObjectShow;
            _showEventHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_SHOW,
                NativeMethods.EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _showEventDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not attach taskbar show watcher: {ex.Message}");
        }
    }

    private static void RemoveTaskbarShowWatcherLocked()
    {
        if (_showEventHook != IntPtr.Zero)
        {
            try { NativeMethods.UnhookWinEvent(_showEventHook); } catch { }
            _showEventHook = IntPtr.Zero;
        }
        _showEventDelegate = null;
    }

    private static void OnWinEventObjectShow(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero || !_shouldStayHidden) return;

        var cls = new StringBuilder(64);
        if (NativeMethods.GetClassName(hwnd, cls, cls.Capacity) <= 0) return;
        string name = cls.ToString();
        if (name.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
        {
            lock (SyncRoot)
            {
                if (_shouldStayHidden && NativeMethods.IsWindowVisible(hwnd))
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                    _isHiddenByUs = true;
                }
            }
        }
    }

    private static List<IntPtr> FindAllTaskbarHandles()
    {
        var handles = new List<IntPtr>(4);

        IntPtr primary = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            handles.Add(primary);
        }

        IntPtr secondary = IntPtr.Zero;
        while (true)
        {
            secondary = NativeMethods.FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null);
            if (secondary == IntPtr.Zero) break;
            handles.Add(secondary);
        }

        return handles;
    }

    #region Windows Shell Actions (Start, Search, Task View, Notification Center, Show Desktop)

    public static void OpenStartMenu() => SendWinCombo(null);
    public static void OpenWindowsSearch() => SendWinCombo(NativeMethods.VK_S);
    public static void OpenTaskView() => SendWinCombo(NativeMethods.VK_TAB);
    public static void OpenNotificationCenter() => SendWinCombo(NativeMethods.VK_N);
    public static void ToggleShowDesktop() => SendWinCombo(NativeMethods.VK_D);

    private static void SendWinCombo(ushort? secondVk)
    {
        try
        {
            var list = new List<NativeMethods.INPUT>(4)
            {
                MakeKeyInput(NativeMethods.VK_LWIN, keyUp: false)
            };
            if (secondVk.HasValue)
            {
                list.Add(MakeKeyInput(secondVk.Value, keyUp: false));
                list.Add(MakeKeyInput(secondVk.Value, keyUp: true));
            }
            list.Add(MakeKeyInput(NativeMethods.VK_LWIN, keyUp: true));

            NativeMethods.SendInput((uint)list.Count, [.. list], System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.INPUT>());
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not invoke Windows shell shortcut: {ex.Message}");
        }
    }

    private static NativeMethods.INPUT MakeKeyInput(ushort vk, bool keyUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0
            }
        }
    };

    #endregion
}
