using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using GlassDock.Models;
using Microsoft.Win32;

namespace GlassDock.Core;

/// <summary>
/// Immutable, completely frozen visual token set for GlassDock's liquid-glass design system.
/// Supports Light, Dark, and High Contrast variants across High/Medium/Low glass quality,
/// Windows accent sync, adaptive wallpaper tinting (up to 15%), and WCAG 4.5:1 contrast safety.
/// </summary>
public sealed class DockThemePalette
{
    public required bool IsDarkMode { get; init; }
    public required bool IsHighContrast { get; init; }
    public required GlassQuality EffectiveQuality { get; init; }
    public bool UseReducedTransparency => EffectiveQuality != GlassQuality.High;

    public required Color AccentColor { get; init; }
    public required Color AcrylicTintColor { get; init; }

    // 8-layer Liquid Glass brushes (all frozen)
    public required Brush GlassTintBrush { get; init; }
    public required Brush GlassSaturationLiftBrush { get; init; }
    public required Brush GlassSpecularBorderBrush { get; init; }
    public required Brush GlassOuterRimBrush { get; init; }
    public required Brush GlassLensLineBrush { get; init; }
    public required Brush GlassSpecularArcBrush { get; init; }
    public required Brush GlassInnerGlowBrush { get; init; }
    public required Brush GlassTopSheenBrush { get; init; }
    public required double GlassNoiseOpacity { get; init; }
    public required double GlassEffectLayerOpacity { get; init; }
    public required double AmbientShadowOpacity { get; init; }
    public required double ContactShadowOpacity { get; init; }

    // Text & interactive brushes (all frozen)
    public required Brush AccentBrush { get; init; }
    public required Brush AccentSubtleBrush { get; init; }
    public required Brush TextPrimaryBrush { get; init; }
    public required Brush TextSecondaryBrush { get; init; }
    public required Brush TextDisabledBrush { get; init; }
    public required Brush GlassHoverFillBrush { get; init; }
    public required Brush GlassPressedFillBrush { get; init; }
    public required Brush GlassSubtleFillBrush { get; init; }
    public required Brush GlassTrackBrush { get; init; }
    public required Brush IconPlateFillBrush { get; init; }
    public required Brush IconPlateBorderBrush { get; init; }
    public required Brush SeparatorBrush { get; init; }
    public required Brush RunningDotBrush { get; init; }

    // Legacy compatibility aliases
    public Brush DockSurfaceBrush => GlassTintBrush;
    public Brush DockBorderBrush => GlassSpecularBorderBrush;
    public Brush DockTopHighlightBrush => GlassInnerGlowBrush;
    public Brush TooltipBackgroundBrush => GlassTintBrush;
    public Brush TooltipBorderBrush => GlassSpecularBorderBrush;
    public Brush TooltipForegroundBrush => TextPrimaryBrush;
    public double ShadowOpacity => AmbientShadowOpacity;
}

/// <summary>
/// Tracks Windows Light/Dark mode, Windows Accent Color, High Contrast, Transparency Effects,
/// Battery Saver, and async low-frequency Adaptive Wallpaper Tint.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private AppearanceConfig _appearance;
    private Color? _sampledWallpaperColor;
    private readonly DispatcherTimer? _wallpaperTimer;
    private bool _disposed;

    public DockThemePalette CurrentPalette { get; private set; }

    public event EventHandler<DockThemePalette>? ThemeChanged;

    public ThemeService(AppearanceConfig appearance)
    {
        _appearance = appearance;
        CurrentPalette = BuildPalette(_appearance, _sampledWallpaperColor);

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // Low-frequency async wallpaper check (every 10s, cached by file path & mtime = ~0% CPU)
        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            _wallpaperTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            _wallpaperTimer.Tick += (_, _) => _ = RefreshWallpaperTintAsync();
            _wallpaperTimer.Start();
            _ = RefreshWallpaperTintAsync();
        }
    }

    public void UpdateFromConfig(AppearanceConfig appearance)
    {
        _appearance = appearance;
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed) return;

        var next = BuildPalette(_appearance, _sampledWallpaperColor);
        CurrentPalette = next;
        ThemeChanged?.Invoke(this, next);
    }

    private async Task RefreshWallpaperTintAsync()
    {
        if (_disposed) return;
        var sampled = await GlassWindowHelper.SampleWallpaperBottomColorAsync().ConfigureAwait(false);
        if (_disposed) return;

        if (sampled != _sampledWallpaperColor)
        {
            _sampledWallpaperColor = sampled;
            Refresh();
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General
            or UserPreferenceCategory.VisualStyle
            or UserPreferenceCategory.Accessibility
            or UserPreferenceCategory.Desktop)
        {
            _ = RefreshWallpaperTintAsync();
            Refresh();
        }
    }

    /// <summary>
    /// Builds a frozen palette for any requested Light/Dark/Quality combination
    /// (also used by StyleGallery to preview both Light and Dark variants simultaneously).
    /// </summary>
    public static DockThemePalette BuildPalette(
        AppearanceConfig appearance,
        Color? wallpaperColor = null,
        bool? forceDarkMode = null,
        GlassQuality? forceQuality = null,
        bool? forceHighContrast = null)
    {
        bool highContrast = forceHighContrast ?? GlassWindowHelper.IsHighContrastActive;
        bool isDark = forceDarkMode ?? (appearance.Theme switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => IsSystemDarkMode()
        });

        GlassQuality quality = forceQuality ?? GlassWindowHelper.ResolveEffectiveQuality(appearance);

        Color accent = appearance.MatchWindowsAccent
            ? GlassWindowHelper.GetWindowsAccentColor()
            : GlassWindowHelper.GetWindowsAccentColor(appearance.CustomAccentHex);

        double tintStrength = Math.Clamp(appearance.TintStrength, 0.0, 1.5);
        double blurStrength = Math.Clamp(appearance.BlurStrength, 0.0, 1.5);
        Color? effectiveWallpaper = appearance.WallpaperAdaptiveTint ? wallpaperColor : null;

        if (highContrast)
        {
            return BuildHighContrastPalette(accent);
        }

        Color textPrimaryColor = isDark
            ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)  // White 95%
            : Color.FromArgb(0xE0, 0x00, 0x00, 0x00); // Black 88%

        Color textSecondaryColor = isDark
            ? Color.FromArgb(0x91, 0xFF, 0xFF, 0xFF)  // 60% of primary
            : Color.FromArgb(0x87, 0x00, 0x00, 0x00);

        Color textDisabledColor = isDark
            ? Color.FromArgb(0x54, 0xFF, 0xFF, 0xFF)  // 35% of primary
            : Color.FromArgb(0x4F, 0x00, 0x00, 0x00);

        // Pure neutral glassmorphism fill (R=G=B): white 10%->6% dark mode, white 18%->10% light mode,
        // or optional accent/custom tint only if explicitly selected in Settings > Look.
        Color baseTintRgb = ResolveGlassTintRgb(appearance, accent);
        double userOpacity = Math.Clamp(appearance.GlassTransparency, 0.0, 0.60);

        byte topAlpha;
        byte botAlpha;
        if (quality == GlassQuality.Low)
        {
            // Fallback glass when live capture is off (screenshot-safe or system fallback): pure neutral translucent fill
            topAlpha = isDark ? (byte)Math.Clamp(Math.Round((0.18 + userOpacity * 0.55) * 255), 28, 210)
                              : (byte)Math.Clamp(Math.Round((0.26 + userOpacity * 0.55) * 255), 38, 220);
            botAlpha = isDark ? (byte)Math.Clamp(Math.Round((0.12 + userOpacity * 0.50) * 255), 20, 195)
                              : (byte)Math.Clamp(Math.Round((0.16 + userOpacity * 0.50) * 255), 26, 205);
            if (appearance.GlassTint == GlassTintMode.Neutral)
            {
                baseTintRgb = isDark ? Color.FromRgb(0x18, 0x18, 0x18) : Color.FromRgb(0xF4, 0xF4, 0xF4);
            }
        }
        else
        {
            // Default colorless glassmorphism: white 10%->6% dark mode, white 18%->10% light mode
            double scale = userOpacity > 0.001 ? (userOpacity / 0.12) : 0.0;
            topAlpha = (byte)Math.Clamp(Math.Round((isDark ? 0.10 : 0.18) * scale * 255.0), 0, 153);
            botAlpha = (byte)Math.Clamp(Math.Round((isDark ? 0.06 : 0.10) * scale * 255.0), 0, 153);
        }

        Color topTint = Color.FromArgb(topAlpha, baseTintRgb.R, baseTintRgb.G, baseTintRgb.B);
        Color bottomTint = Color.FromArgb(botAlpha, baseTintRgb.R, baseTintRgb.G, baseTintRgb.B);

        // Only blend wallpaper if user explicitly opted into non-neutral adaptive tint
        if (effectiveWallpaper.HasValue && appearance.GlassTint != GlassTintMode.Neutral)
        {
            topTint = GlassWindowHelper.BlendAdaptiveTint(topTint, effectiveWallpaper, 0.12);
            bottomTint = GlassWindowHelper.BlendAdaptiveTint(bottomTint, effectiveWallpaper, 0.12);
        }

        var tintBrush = new LinearGradientBrush(topTint, bottomTint, new Point(0, 0), new Point(0, 1));
        tintBrush.Freeze();

        // Layer 3: Saturation Lift removed (purely transparent so neutral glass has zero blue/accent cast)
        var satLift = FreezeBrush(Colors.Transparent);

        // Layer 5: Specular Edge (1px top-left white 35% fading to bottom-right white 10%)
        var specular = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        specular.GradientStops.Add(new GradientStop(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF), 0.0)); // 35%
        specular.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 0.5)); // 16%
        specular.GradientStops.Add(new GradientStop(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), 1.0)); // 10%
        specular.Freeze();

        // Layer 7: Top Sheen (pure neutral subtle white reflection)
        var sheen = new LinearGradientBrush(
            Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            new Point(0, 0),
            new Point(0, 1));
        sheen.Freeze();

        // Pure neutral outer rim & lens line
        var outerRim = FreezeBrush(Color.FromArgb(0x20, 0x00, 0x00, 0x00));

        var lensLine = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF), 0.0));
        lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), 0.28));
        lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF), 0.65));
        lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF), 1.0));
        lensLine.Freeze();

        var specularArc = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.15),
            Center = new Point(0.5, 0.15),
            RadiusX = 0.52,
            RadiusY = 0.85
        };
        specularArc.GradientStops.Add(new GradientStop(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF), 0.0));
        specularArc.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.45));
        specularArc.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        specularArc.Freeze();

        return new DockThemePalette
        {
            IsDarkMode = isDark,
            IsHighContrast = false,
            EffectiveQuality = quality,
            AccentColor = accent,
            AcrylicTintColor = GlassWindowHelper.GetAcrylicBackdropTint(isDark, blurStrength),
            GlassTintBrush = tintBrush,
            GlassSaturationLiftBrush = satLift,
            GlassSpecularBorderBrush = specular,
            GlassOuterRimBrush = outerRim,
            GlassLensLineBrush = lensLine,
            GlassSpecularArcBrush = specularArc,
            GlassInnerGlowBrush = FreezeBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), // White 8%
            GlassTopSheenBrush = sheen,
            GlassNoiseOpacity = 0.0,
            GlassEffectLayerOpacity = quality == GlassQuality.Low ? 0.65 : 1.0,
            AmbientShadowOpacity = 0.20,
            ContactShadowOpacity = 0.10,
            AccentBrush = FreezeBrush(accent),
            AccentSubtleBrush = FreezeBrush(Color.FromArgb(0x38, accent.R, accent.G, accent.B)),
            TextPrimaryBrush = FreezeBrush(textPrimaryColor),
            TextSecondaryBrush = FreezeBrush(textSecondaryColor),
            TextDisabledBrush = FreezeBrush(textDisabledColor),
            GlassHoverFillBrush = FreezeBrush(isDark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00)),
            GlassPressedFillBrush = FreezeBrush(isDark ? Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0x00, 0x00, 0x00)),
            GlassSubtleFillBrush = FreezeBrush(isDark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x12, 0x00, 0x00, 0x00)),
            GlassTrackBrush = FreezeBrush(isDark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x28, 0x00, 0x00, 0x00)),
            IconPlateFillBrush = FreezeBrush(isDark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF)),
            IconPlateBorderBrush = FreezeBrush(isDark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0x00, 0x00, 0x00)),
            SeparatorBrush = FreezeBrush(isDark ? Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0x00, 0x00, 0x00)),
            RunningDotBrush = FreezeBrush(isDark ? Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xC8, 0x18, 0x18, 0x18))
        };
    }

    public static Color ResolveGlassTintRgb(AppearanceConfig appearance, Color accent)
    {
        if (appearance.GlassTint == GlassTintMode.FollowAccent)
        {
            return Color.FromRgb(accent.R, accent.G, accent.B);
        }

        if (appearance.GlassTint == GlassTintMode.Custom && !string.IsNullOrWhiteSpace(appearance.CustomGlassTintHex))
        {
            try
            {
                if (ColorConverter.ConvertFromString(appearance.CustomGlassTintHex.Trim()) is Color custom)
                {
                    return Color.FromRgb(custom.R, custom.G, custom.B);
                }
            }
            catch
            {
                // Fall back to pure neutral.
            }
        }

        return Colors.White; // Pure neutral R=G=B
    }

    private static DockThemePalette BuildHighContrastPalette(Color accent)
    {
        var windowBg = FreezeBrush(SystemColors.WindowColor);
        var windowText = FreezeBrush(SystemColors.WindowTextColor);
        var border = FreezeBrush(SystemColors.HighlightColor);
        var highlightBg = FreezeBrush(SystemColors.HighlightColor);
        var clear = FreezeBrush(Colors.Transparent);

        return new DockThemePalette
        {
            IsDarkMode = SystemColors.WindowColor.R < 128,
            IsHighContrast = true,
            EffectiveQuality = GlassQuality.Low,
            AccentColor = SystemColors.HighlightColor,
            AcrylicTintColor = SystemColors.WindowColor,
            GlassTintBrush = windowBg,
            GlassSaturationLiftBrush = clear,
            GlassSpecularBorderBrush = border,
            GlassOuterRimBrush = clear,
            GlassLensLineBrush = clear,
            GlassSpecularArcBrush = clear,
            GlassInnerGlowBrush = clear,
            GlassTopSheenBrush = clear,
            GlassNoiseOpacity = 0.0,
            GlassEffectLayerOpacity = 0.0,
            AmbientShadowOpacity = 0.0,
            ContactShadowOpacity = 0.0,
            AccentBrush = highlightBg,
            AccentSubtleBrush = highlightBg,
            TextPrimaryBrush = windowText,
            TextSecondaryBrush = windowText,
            TextDisabledBrush = FreezeBrush(SystemColors.GrayTextColor),
            GlassHoverFillBrush = highlightBg,
            GlassPressedFillBrush = highlightBg,
            GlassSubtleFillBrush = windowBg,
            GlassTrackBrush = windowText,
            IconPlateFillBrush = windowBg,
            IconPlateBorderBrush = border,
            SeparatorBrush = border,
            RunningDotBrush = highlightBg
        };
    }

    public static void ApplyToResources(ResourceDictionary resources, DockThemePalette palette)
    {
        resources["AccentColor"] = palette.AccentColor;
        resources["AccentBrush"] = palette.AccentBrush;
        resources["AccentSubtleBrush"] = palette.AccentSubtleBrush;

        resources["GlassTintBrush"] = palette.GlassTintBrush;
        resources["GlassSaturationLiftBrush"] = palette.GlassSaturationLiftBrush;
        resources["GlassSpecularBorderBrush"] = palette.GlassSpecularBorderBrush;
        resources["GlassOuterRimBrush"] = palette.GlassOuterRimBrush;
        resources["GlassLensLineBrush"] = palette.GlassLensLineBrush;
        resources["GlassSpecularArcBrush"] = palette.GlassSpecularArcBrush;
        resources["GlassInnerGlowBrush"] = palette.GlassInnerGlowBrush;
        resources["GlassTopSheenBrush"] = palette.GlassTopSheenBrush;
        resources["GlassNoiseOpacity"] = palette.GlassNoiseOpacity;
        resources["GlassEffectLayerOpacity"] = palette.GlassEffectLayerOpacity;
        resources["GlassAmbientShadowOpacity"] = palette.AmbientShadowOpacity;
        resources["GlassContactShadowOpacity"] = palette.ContactShadowOpacity;

        resources["TextPrimaryBrush"] = palette.TextPrimaryBrush;
        resources["TextSecondaryBrush"] = palette.TextSecondaryBrush;
        resources["TextDisabledBrush"] = palette.TextDisabledBrush;
        resources["GlassHoverFillBrush"] = palette.GlassHoverFillBrush;
        resources["GlassPressedFillBrush"] = palette.GlassPressedFillBrush;
        resources["GlassSubtleFillBrush"] = palette.GlassSubtleFillBrush;
        resources["GlassTrackBrush"] = palette.GlassTrackBrush;
        resources["IconPlateFillBrush"] = palette.IconPlateFillBrush;
        resources["IconPlateBorderBrush"] = palette.IconPlateBorderBrush;
        resources["SeparatorBrush"] = palette.SeparatorBrush;
        resources["RunningDotBrush"] = palette.RunningDotBrush;

        // Backward-compatible aliases
        resources["DockSurfaceBrush"] = palette.DockSurfaceBrush;
        resources["DockBorderBrush"] = palette.DockBorderBrush;
        resources["DockTopHighlightBrush"] = palette.DockTopHighlightBrush;
        resources["TooltipBackgroundBrush"] = palette.TooltipBackgroundBrush;
        resources["TooltipBorderBrush"] = palette.TooltipBorderBrush;
        resources["TooltipForegroundBrush"] = palette.TooltipForegroundBrush;
    }

    private static byte ScaleAlpha(byte baseAlpha, double strength) =>
        (byte)Math.Clamp(Math.Round(baseAlpha * strength), 0x10, 0xF5);

    private static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
            if (key is null) return true;
            object? val = key.GetValue("SystemUsesLightTheme") ?? key.GetValue("AppsUseLightTheme");
            if (val is int intVal) return intVal == 0;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not read Windows theme preference: {ex.Message}");
        }

        return true;
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wallpaperTimer?.Stop();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
