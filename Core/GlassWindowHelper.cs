using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GlassDock.Models;
using Microsoft.Win32;

namespace GlassDock.Core;

/// <summary>
/// Unified Win32 visual helper for GlassDock's liquid-glass system:
/// - Strategy A Acrylic blur-behind (AllowsTransparency=False + SetWindowCompositionAttribute + rounded region)
/// - DWM corner preference (Windows 11) and fallback handling
/// - Windows Accent Color, Battery Saver, Animation Effects, and High Contrast queries
/// - Async low-frequency wallpaper color sampling for adaptive glass tinting (up to 15% blend)
/// - WCAG 4.5:1 text-on-glass contrast enforcement
/// </summary>
public static class GlassWindowHelper
{
    public static readonly Color DefaultAccentColor = Color.FromRgb(0x0A, 0x84, 0xFF);

    private static string? _cachedWallpaperPath;
    private static DateTime _cachedWallpaperWriteUtc;
    private static Color? _cachedWallpaperBottomColor;

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag; // 1 = Battery Saver On
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    public static bool IsHighContrastActive => SystemParameters.HighContrast;

    public static bool IsBatterySaverActive()
    {
        try
        {
            if (GetSystemPowerStatus(out var s))
            {
                return s.SystemStatusFlag == 1;
            }
        }
        catch
        {
            // Ignore.
        }
        return false;
    }

    /// <summary>
    /// Reads Windows "Animation effects" (SPI_GETCLIENTAREAANIMATION).
    /// When false, all GlassDock animations use instant transitions (0 ms).
    /// </summary>
    public static bool AreAnimationsEnabled()
    {
        try
        {
            if (NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETCLIENTAREAANIMATION, 0, out bool enabled, 0))
            {
                return enabled;
            }
        }
        catch
        {
            // Default to enabled if API unavailable.
        }
        return true;
    }

    /// <summary>
    /// Reads the user's Windows accent color from DWM registry, falling back to #0A84FF.
    /// </summary>
    public static Color GetWindowsAccentColor(string? customHex = null)
    {
        if (!string.IsNullOrWhiteSpace(customHex))
        {
            try
            {
                if (ColorConverter.ConvertFromString(customHex.Trim()) is Color parsed)
                {
                    return Color.FromRgb(parsed.R, parsed.G, parsed.B);
                }
            }
            catch
            {
                // Fall through to Windows accent.
            }
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
            {
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                return Color.FromRgb(r, g, b);
            }
        }
        catch
        {
            // Fall back cleanly.
        }

        return DefaultAccentColor;
    }

    public static bool IsSystemTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("EnableTransparency") is int val)
            {
                return val != 0;
            }
        }
        catch
        {
            // Default true.
        }
        return true;
    }

    private static string? _runtimeFallbackReason;
    private static string? _lastLoggedFallbackReason;

    /// <summary>
    /// Returns the active automatic fallback reason if Liquid Glass live refraction cannot run right now,
    /// or null when full live Liquid Glass refraction is active.
    /// </summary>
    public static string? GetAutomaticFallbackReason(AppearanceConfig? appearance = null)
    {
        if (IsHighContrastActive) return "Windows High Contrast mode is active";
        if (!IsSystemTransparencyEnabled()) return "Windows transparency effects are turned off";
        if (IsBatterySaverActive()) return "Battery Saver is active";
        if (appearance?.ShowInScreenshots == true) return "Show GlassDock in screenshots and recordings is enabled";
        if (!LiquidGlassShaderEffect.IsSupported) return "Liquid Glass HLSL shader is unavailable on this GPU/system";
        return _runtimeFallbackReason;
    }

    public static void RecordRuntimeFallback(string? reason)
    {
        _runtimeFallbackReason = string.IsNullOrWhiteSpace(reason) ? null : reason;
        if (_runtimeFallbackReason is not null && !string.Equals(_lastLoggedFallbackReason, _runtimeFallbackReason, StringComparison.Ordinal))
        {
            _lastLoggedFallbackReason = _runtimeFallbackReason;
            Logger.Warn($"Liquid Glass automatic fallback active: {_runtimeFallbackReason}");
        }
        else if (_runtimeFallbackReason is null)
        {
            _lastLoggedFallbackReason = null;
        }
    }

    /// <summary>
    /// Resolves effective GlassQuality strictly via automatic system/failure fallback
    /// (Liquid Glass is the only user style).
    /// </summary>
    public static GlassQuality ResolveEffectiveQuality(AppearanceConfig appearance)
    {
        if (GetAutomaticFallbackReason(appearance) is not null)
        {
            return GlassQuality.Low;
        }

        return GlassQuality.High;
    }

    /// <summary>
    /// Computes the Acrylic GradientColor for SetWindowCompositionAttribute
    /// (#14FFFFFF in light mode, #1A101018 in dark mode, modulated by BlurStrength).
    /// </summary>
    public static Color GetAcrylicBackdropTint(bool isDarkMode, double blurStrength = 1.0)
    {
        double strength = Math.Clamp(blurStrength, 0.25, 1.5);
        if (isDarkMode)
        {
            byte alpha = (byte)Math.Clamp(Math.Round(0x1A * strength), 0x08, 0x45);
            return Color.FromArgb(alpha, 0x10, 0x10, 0x18);
        }
        else
        {
            byte alpha = (byte)Math.Clamp(Math.Round(0x14 * strength), 0x06, 0x38);
            return Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF);
        }
    }

    /// <summary>
    /// Applies Windows 11 DWM rounded corner preference (useful for native 8px dialogs).
    /// Note: For large macOS radii (20px/24px/28px), GlassDock uses Strategy A (AllowsTransparency=False
    /// + ACCENT_ENABLE_ACRYLICBLURBEHIND + exact SetWindowRgn) combined with WPF's anti-aliased
    /// specular border overlay in GlassPanel so the edge is crisp and shadows never clip.
    /// </summary>
    public static bool TryApplyDwmRoundedCorners(Window window, bool small = false)
    {
        if (!WindowBackdropHelper.IsAcrylicSupported) return false;

        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return false;

            int pref = small ? NativeMethods.DWMWCP_ROUNDSMALL : NativeMethods.DWMWCP_ROUND;
            return NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int)) == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryEnableLiquidGlassBlur(Window backdropWindow, bool isDarkMode, double blurStrength = 1.0)
    {
        var tint = GetAcrylicBackdropTint(isDarkMode, blurStrength);
        return WindowBackdropHelper.TryEnableAcrylicBlur(backdropWindow, tint);
    }

    /// <summary>
    /// Asynchronously samples the average color of the bottom strip of the user's current
    /// Windows desktop wallpaper (cached by file path & timestamp so idle CPU stays 0%).
    /// </summary>
    public static Task<Color?> SampleWallpaperBottomColorAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                string? path = key?.GetValue("WallPaper") as string;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return (Color?)null;
                }

                DateTime writeUtc = File.GetLastWriteTimeUtc(path);
                if (string.Equals(path, _cachedWallpaperPath, StringComparison.OrdinalIgnoreCase)
                    && writeUtc == _cachedWallpaperWriteUtc
                    && _cachedWallpaperBottomColor.HasValue)
                {
                    return _cachedWallpaperBottomColor;
                }

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 64; // WIC decodes directly at 64px width (< 3ms, < 50KB RAM)
                bmp.StreamSource = fs;
                bmp.EndInit();
                bmp.Freeze();

                var formatted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                formatted.Freeze();

                int w = formatted.PixelWidth;
                int h = formatted.PixelHeight;
                if (w <= 0 || h <= 0) return (Color?)null;

                int stride = w * 4;
                byte[] pixels = new byte[stride * h];
                formatted.CopyPixels(pixels, stride, 0);

                // Sample bottom 20% strip behind the dock
                int startY = Math.Max(0, (int)(h * 0.80));
                long sumR = 0, sumG = 0, sumB = 0, count = 0;

                for (int y = startY; y < h; y++)
                {
                    int rowOffset = y * stride;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = rowOffset + (x * 4);
                        sumB += pixels[idx];
                        sumG += pixels[idx + 1];
                        sumR += pixels[idx + 2];
                        count++;
                    }
                }

                if (count == 0) return (Color?)null;

                var avg = Color.FromRgb((byte)(sumR / count), (byte)(sumG / count), (byte)(sumB / count));
                _cachedWallpaperPath = path;
                _cachedWallpaperWriteUtc = writeUtc;
                _cachedWallpaperBottomColor = avg;
                return (Color?)avg;
            }
            catch (Exception ex)
            {
                Logger.Warn($"Wallpaper adaptive tint sampling skipped: {ex.Message}");
                return (Color?)null;
            }
        });
    }

    /// <summary>
    /// Nudges a base glass tint color up to 15% toward the sampled wallpaper color.
    /// </summary>
    public static Color BlendAdaptiveTint(Color baseTint, Color? wallpaperColor, double amount = 0.15)
    {
        if (!wallpaperColor.HasValue) return baseTint;

        double t = Math.Clamp(amount, 0.0, 0.15);
        byte r = (byte)Math.Round(baseTint.R + ((wallpaperColor.Value.R - baseTint.R) * t));
        byte g = (byte)Math.Round(baseTint.G + ((wallpaperColor.Value.G - baseTint.G) * t));
        byte b = (byte)Math.Round(baseTint.B + ((wallpaperColor.Value.B - baseTint.B) * t));
        return Color.FromArgb(baseTint.A, r, g, b);
    }

    /// <summary>
    /// Ensures primary text over the composite of tint + wallpaper achieves at least 4.5:1 WCAG contrast;
    /// if not, deepens the tint alpha smoothly until 4.5:1 is met.
    /// </summary>
    public static Color EnsureReadableTintContrast(Color tintColor, Color textColor, Color? wallpaperBg)
    {
        Color behind = wallpaperBg ?? (textColor.R > 128 ? Color.FromRgb(120, 128, 145) : Color.FromRgb(170, 178, 190));

        byte alpha = tintColor.A;
        for (int step = 0; step < 10; step++)
        {
            double a = alpha / 255.0;
            Color composited = Color.FromRgb(
                (byte)Math.Round(tintColor.R * a + behind.R * (1.0 - a)),
                (byte)Math.Round(tintColor.G * a + behind.G * (1.0 - a)),
                (byte)Math.Round(tintColor.B * a + behind.B * (1.0 - a)));

            if (ComputeContrastRatio(textColor, composited) >= 4.5)
            {
                return Color.FromArgb(alpha, tintColor.R, tintColor.G, tintColor.B);
            }

            alpha = (byte)Math.Min(245, alpha + 18);
        }

        return Color.FromArgb(alpha, tintColor.R, tintColor.G, tintColor.B);
    }

    public static double ComputeContrastRatio(Color fg, Color bg)
    {
        double l1 = RelativeLuminance(fg);
        double l2 = RelativeLuminance(bg);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(Color c)
    {
        static double Linear(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }
}
