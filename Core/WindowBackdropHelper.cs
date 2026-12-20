using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GlassDock.Core;

/// <summary>
/// Safe Win32 helper for Acrylic blur-behind, rounded window clipping,
/// extended styles (toolwindow/no-activate), and monitor metrics.
/// </summary>
public static class WindowBackdropHelper
{
    // Windows 11 starts at build 22000. On Windows 10 or older systems,
    // we fall back cleanly to a solid glass-tinted background.
    private const int Windows11MinBuild = 22000;

    public static bool IsAcrylicSupported =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, Windows11MinBuild);

    /// <summary>
    /// Configures a window as a non-activating tool window (hidden from Alt+Tab)
    /// and optionally click-through (for the backdrop blur layer).
    /// </summary>
    public static void ApplyDockWindowStyles(Window window, bool clickThrough)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;

            if (clickThrough)
            {
                exStyle |= NativeMethods.WS_EX_TRANSPARENT;
            }

            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to apply dock extended window styles.", ex);
        }
    }

    /// <summary>
    /// Enables ACCENT_ENABLE_ACRYLICBLURBEHIND with the specified ARGB tint color.
    /// Returns false if unsupported or if the Win32 call fails so caller can fall back safely.
    /// </summary>
    public static bool TryEnableAcrylicBlur(Window window, Color tintColor)
    {
        if (!IsAcrylicSupported)
        {
            return false;
        }

        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return false;

            // ACCENT_ENABLE_ACRYLICBLURBEHIND requires non-zero alpha and ABGR byte ordering.
            byte alpha = tintColor.A == 0 ? (byte)1 : tintColor.A;
            uint abgrColor = ((uint)alpha << 24)
                           | ((uint)tintColor.B << 16)
                           | ((uint)tintColor.G << 8)
                           | tintColor.R;

            var accent = new NativeMethods.AccentPolicy
            {
                AccentState = NativeMethods.AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = abgrColor,
                AnimationId = 0
            };

            return ApplyAccentPolicy(hwnd, accent);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to enable Acrylic blur-behind.", ex);
            return false;
        }
    }

    /// <summary>
    /// Disables Acrylic/blur composition on a window.
    /// </summary>
    public static void DisableBlur(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var accent = new NativeMethods.AccentPolicy
            {
                AccentState = NativeMethods.AccentState.ACCENT_DISABLED,
                AccentFlags = 0,
                GradientColor = 0,
                AnimationId = 0
            };

            ApplyAccentPolicy(hwnd, accent);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to disable window blur.", ex);
        }
    }

    private static bool ApplyAccentPolicy(IntPtr hwnd, NativeMethods.AccentPolicy accent)
    {
        int size = Marshal.SizeOf<NativeMethods.AccentPolicy>();
        IntPtr accentPtr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, accentPtr, false);
            var data = new NativeMethods.WindowCompositionAttributeData
            {
                Attribute = NativeMethods.WindowCompositionAttribute.WCA_ACCENT_POLICY,
                SizeOfData = size,
                Data = accentPtr
            };

            return NativeMethods.SetWindowCompositionAttribute(hwnd, ref data) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(accentPtr);
        }
    }

    /// <summary>
    /// Clips a window's HWND region to exact rounded corners in physical pixels,
    /// ensuring Acrylic blur conforms strictly to the dock's rounded pill shape.
    /// </summary>
    public static void ApplyRoundedWindowRegion(Window window, int pixelWidth, int pixelHeight, int cornerRadiusPx)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0) return;

        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int ellipse = Math.Max(0, cornerRadiusPx * 2);
            IntPtr hRgn = NativeMethods.CreateRoundRectRgn(
                0,
                0,
                pixelWidth + 1,
                pixelHeight + 1,
                ellipse,
                ellipse);

            if (hRgn == IntPtr.Zero) return;

            // Note: When SetWindowRgn succeeds (non-zero), Windows owns hRgn and frees it.
            // Only delete hRgn if SetWindowRgn fails.
            if (NativeMethods.SetWindowRgn(hwnd, hRgn, true) == 0)
            {
                NativeMethods.DeleteObject(hRgn);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to apply rounded window region.", ex);
        }
    }

    /// <summary>
    /// Positions the backdrop window in exact physical pixels immediately behind the dock window.
    /// </summary>
    public static void PositionBackdropBehind(Window backdropWindow, Window dockWindow, int xPx, int yPx, int widthPx, int heightPx)
    {
        try
        {
            var backdropHwnd = new WindowInteropHelper(backdropWindow).Handle;
            var dockHwnd = new WindowInteropHelper(dockWindow).Handle;
            if (backdropHwnd == IntPtr.Zero || dockHwnd == IntPtr.Zero) return;

            NativeMethods.SetWindowPos(
                backdropHwnd,
                dockHwnd,
                xPx,
                yPx,
                Math.Max(1, widthPx),
                Math.Max(1, heightPx),
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to synchronize backdrop window position.", ex);
        }
    }

    /// <summary>
    /// Returns the primary monitor's work area and full bounds in physical pixels.
    /// </summary>
    internal static (NativeMethods.RECT WorkAreaPx, NativeMethods.RECT MonitorBoundsPx) GetPrimaryMonitorRects()
    {
        try
        {
            IntPtr hMon = NativeMethods.MonitorFromPoint(
                new NativeMethods.POINT { X = 0, Y = 0 },
                NativeMethods.MONITOR_DEFAULTTOPRIMARY);

            var info = new NativeMethods.MONITORINFO
            {
                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>()
            };

            if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref info))
            {
                return (info.rcWork, info.rcMonitor);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to query primary monitor info.", ex);
        }

        // Safe fallback using WPF SystemParameters
        var work = SystemParameters.WorkArea;
        var rect = new NativeMethods.RECT
        {
            Left = (int)Math.Round(work.Left),
            Top = (int)Math.Round(work.Top),
            Right = (int)Math.Round(work.Right),
            Bottom = (int)Math.Round(work.Bottom)
        };
        return (rect, rect);
    }
}
