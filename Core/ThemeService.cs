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
        if (!forceQuality.HasValue && appearance.GlassStyle == GlassStyleMode.Solid)
        {
            quality = GlassQuality.Low;
        }

        Color accent = appearance.MatchWindowsAccent
            ? GlassWindowHelper.GetWindowsAccentColor()
            : GlassWindowHelper.GetWindowsAccentColor(appearance.CustomAccentHex);

        double tintStrength = Math.Clamp(appearance.TintStrength, 0.5, 1.5);
        if (appearance.GlassStyle == GlassStyleMode.Clear)
        {
            tintStrength *= 0.65;
        }

        double blurStrength = Math.Clamp(appearance.BlurStrength, 0.25, 1.5);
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

        // Layer 2: Vertical Tint Gradient (modulated by GlassQuality, TintStrength, Adaptive Wallpaper Tint & 4.5:1 Contrast)
        Color topTint;
        Color bottomTint;

        if (isDark)
        {
            byte topAlpha = quality switch
            {
                GlassQuality.High => ScaleAlpha(0x73, tintStrength),    // ~45%
                GlassQuality.Medium => ScaleAlpha(0xBD, tintStrength),  // ~74% faux glass
                _ => 0xEC                                               // solid low-transparency
            };
            byte botAlpha = quality switch
            {
                GlassQuality.High => ScaleAlpha(0x99, tintStrength),    // ~60%
                GlassQuality.Medium => ScaleAlpha(0xD6, tintStrength),  // ~84% faux glass
                _ => 0xF5
            };

            topTint = Color.FromArgb(topAlpha, 0x1C, 0x1C, 0x24);
            bottomTint = Color.FromArgb(botAlpha, 0x10, 0x10, 0x16);
        }
        else
        {
            byte topAlpha = quality switch
            {
                GlassQuality.High => ScaleAlpha(0x61, tintStrength),    // ~38%
                GlassQuality.Medium => ScaleAlpha(0xC8, tintStrength),  // ~78% faux glass
                _ => 0xEE                                               // solid low-transparency
            };
            byte botAlpha = quality switch
            {
                GlassQuality.High => ScaleAlpha(0x38, tintStrength),    // ~22%
                GlassQuality.Medium => ScaleAlpha(0xB0, tintStrength),  // ~69% faux glass
                _ => 0xE6
            };

            topTint = Color.FromArgb(topAlpha, 0xFF, 0xFF, 0xFF);
            bottomTint = Color.FromArgb(botAlpha, 0xF8, 0xFA, 0xFE);
        }

        // Apply subtle up-to-15% adaptive wallpaper tint
        topTint = GlassWindowHelper.BlendAdaptiveTint(topTint, effectiveWallpaper, 0.15);
        bottomTint = GlassWindowHelper.BlendAdaptiveTint(bottomTint, effectiveWallpaper, 0.15);

        // Enforce WCAG 4.5:1 readability over sampled wallpaper (auto-deepen tint if needed)
        topTint = GlassWindowHelper.EnsureReadableTintContrast(topTint, textPrimaryColor, effectiveWallpaper);
        bottomTint = GlassWindowHelper.EnsureReadableTintContrast(bottomTint, textPrimaryColor, effectiveWallpaper);

        if (appearance.GlassStyle == GlassStyleMode.Solid)
        {
            topTint.A = bottomTint.A = 255;
        }

        var tintBrush = new LinearGradientBrush(topTint, bottomTint, new Point(0, 0), new Point(0, 1));
        tintBrush.Freeze();

        // Layer 3: Saturation Lift (accent at 6% from bottom-left)
        var satLift = new LinearGradientBrush(
            Color.FromArgb(0x0F, accent.R, accent.G, accent.B),
            Color.FromArgb(0x00, accent.R, accent.G, accent.B),
            new Point(0, 1),
            new Point(0.85, 0.15));
        satLift.Freeze();

        // Layer 5: Specular Edge (1px diagonal gradient: light 65->10->35%, dark 45->6->22%)
        var specular = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        if (isDark)
        {
            specular.GradientStops.Add(new GradientStop(Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF), 0.0));
            specular.GradientStops.Add(new GradientStop(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF), 0.5));
            specular.GradientStops.Add(new GradientStop(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), 1.0));
        }
        else
        {
            specular.GradientStops.Add(new GradientStop(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF), 0.0));
            specular.GradientStops.Add(new GradientStop(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), 0.5));
            specular.GradientStops.Add(new GradientStop(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF), 1.0));
        }
        specular.Freeze();

        // Layer 7: Top Sheen (top 35% at 10% opacity white->transparent)
        var sheen = new LinearGradientBrush(
            Color.FromArgb(isDark ? (byte)0x0B : (byte)0x12, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            new Point(0, 0),
            new Point(0, 1));
        sheen.Freeze();

        // Refraction-like double lens rim (subtle dark outer edge + luminous inner gradient lens line)
        var outerRim = FreezeBrush(isDark
            ? Color.FromArgb(0x3D, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x1C, 0x00, 0x00, 0x00));

        var lensLine = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        if (isDark)
        {
            lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF), 0.0));
            lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF), 0.28));
            lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 0.65));
            lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF), 1.0));
        }
        else
        {
            lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 0.0));
            lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF), 0.28));
            lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF), 0.65));
            lensLine.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 1.0));
        }
        lensLine.Freeze();

        var specularArc = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.15),
            Center = new Point(0.5, 0.15),
            RadiusX = 0.52,
            RadiusY = 0.85
        };
        specularArc.GradientStops.Add(new GradientStop(Color.FromArgb(isDark ? (byte)0x5C : (byte)0x96, 0xFF, 0xFF, 0xFF), 0.0));
        specularArc.GradientStops.Add(new GradientStop(Color.FromArgb(isDark ? (byte)0x1E : (byte)0x38, 0xFF, 0xFF, 0xFF), 0.45));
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
            GlassNoiseOpacity = quality == GlassQuality.Low ? 0 : 0.006,
            GlassEffectLayerOpacity = quality == GlassQuality.Low ? 0.65 : 1.0,
            AmbientShadowOpacity = isDark ? 0.40 : 0.22,
            ContactShadowOpacity = 0.12,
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
            RunningDotBrush = FreezeBrush(isDark ? Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xC8, 0x14, 0x16, 0x1E))
        };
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
