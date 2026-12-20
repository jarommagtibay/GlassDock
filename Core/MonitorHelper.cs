using System.Runtime.InteropServices;

namespace GlassDock.Core;

internal sealed record MonitorDescriptor(
    IntPtr Handle,
    bool IsPrimary,
    NativeMethods.RECT MonitorBoundsPx,
    NativeMethods.RECT WorkAreaPx,
    string DeviceName = "",
    double DpiScale = 1.0);

/// <summary>
/// Enumerates physical monitors via Win32 EnumDisplayMonitors for multi-monitor dock placement,
/// including per-monitor device key and effective DPI scale.
/// </summary>
internal static class MonitorHelper
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;
    private const int MDT_EFFECTIVE_DPI = 0;

    public static List<MonitorDescriptor> GetAllMonitors()
    {
        var list = new List<MonitorDescriptor>();
        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
            {
                var info = new NativeMethods.MONITORINFOEX
                {
                    cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
                };
                if (NativeMethods.GetMonitorInfoEx(hMon, ref info))
                {
                    bool isPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                    double dpiScale = QueryMonitorDpiScale(hMon);
                    string key = !string.IsNullOrWhiteSpace(info.szDevice)
                        ? info.szDevice.Trim()
                        : $"{info.rcMonitor.Width}x{info.rcMonitor.Height}@{info.rcMonitor.Left},{info.rcMonitor.Top}";
                    list.Add(new MonitorDescriptor(hMon, isPrimary, info.rcMonitor, info.rcWork, key, dpiScale));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed enumerating display monitors.", ex);
        }

        if (list.Count == 0)
        {
            var (work, bounds) = WindowBackdropHelper.GetPrimaryMonitorRects();
            list.Add(new MonitorDescriptor(IntPtr.Zero, true, bounds, work, "PRIMARY", 1.0));
        }

        // Always keep primary monitor first
        return [.. list.OrderByDescending(m => m.IsPrimary)];
    }

    private static double QueryMonitorDpiScale(IntPtr hMon)
    {
        if (hMon == IntPtr.Zero) return 1.0;
        try
        {
            if (NativeMethods.GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX >= 48)
            {
                return Math.Clamp(dpiX / 96.0, 0.75, 4.0);
            }
        }
        catch
        {
            // Older OS fallback
        }
        return 1.0;
    }
}
