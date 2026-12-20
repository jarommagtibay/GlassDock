using System.IO;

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
    private static readonly string Marker = Path.Combine(Logger.AppDataDirectory, "taskbar-hidden");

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
                Directory.CreateDirectory(Logger.AppDataDirectory);
                var targets = FindAllTaskbarHandles().Where(NativeMethods.IsWindowVisible).ToList();
                if (targets.Count == 0) return;
                File.WriteAllText(Marker, "GlassDock");
                foreach (var hwnd in targets)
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
            if (!_isHiddenByUs && !File.Exists(Marker)) return;

            try
            {
                var handles = FindAllTaskbarHandles();
                if (handles.Count == 0) return;
                foreach (var hwnd in handles)
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
                }
                File.Delete(Marker);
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
