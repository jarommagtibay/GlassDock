using System.Runtime.InteropServices;

namespace GlassDock.Core;

internal sealed record MonitorDescriptor(
    IntPtr Handle,
    bool IsPrimary,
    NativeMethods.RECT MonitorBoundsPx,
    NativeMethods.RECT WorkAreaPx);

/// <summary>
/// Enumerates physical monitors via Win32 EnumDisplayMonitors for multi-monitor dock placement.
/// </summary>
internal static class MonitorHelper
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    public static List<MonitorDescriptor> GetAllMonitors()
    {
        var list = new List<MonitorDescriptor>();
        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
            {
                var info = new NativeMethods.MONITORINFO
                {
                    cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>()
                };
                if (NativeMethods.GetMonitorInfo(hMon, ref info))
                {
                    bool isPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                    list.Add(new MonitorDescriptor(hMon, isPrimary, info.rcMonitor, info.rcWork));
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
            list.Add(new MonitorDescriptor(IntPtr.Zero, true, bounds, work));
        }

        // Always keep primary monitor first
        return [.. list.OrderByDescending(m => m.IsPrimary)];
    }
}
