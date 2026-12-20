namespace GlassDock.Core;

/// <summary>
/// Crash-safe controller for hiding and restoring the native Windows taskbar
/// across primary (Shell_TrayWnd) and secondary (Shell_SecondaryTrayWnd) monitors.
/// RestoreAllTaskbars() is idempotent and safe to invoke from crash/exit handlers.
/// </summary>
public static class TaskbarHelper
{
    private static readonly object SyncRoot = new();
    private static bool _isHiddenByUs;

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
            try
            {
                foreach (var hwnd in FindAllTaskbarHandles())
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                }
                _isHiddenByUs = true;
                Logger.Info("Native Windows taskbar hidden.");
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to hide Windows taskbar.", ex);
            }
        }
    }

    public static void RestoreAllTaskbars()
    {
        lock (SyncRoot)
        {
            if (!_isHiddenByUs) return;

            try
            {
                foreach (var hwnd in FindAllTaskbarHandles())
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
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
}
