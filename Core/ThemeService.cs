using System.Windows.Media;
using GlassDock.Models;
using Microsoft.Win32;

namespace GlassDock.Core;

/// <summary>
/// Immutable, frozen set of brushes and colors for the current theme.
/// All Brush instances are frozen to minimize WPF memory and CPU overhead.
/// </summary>
public sealed class DockThemePalette
{
    public required bool IsDarkMode { get; init; }
    public required bool UseReducedTransparency { get; init; }
    public required Color AcrylicTintColor { get; init; }
    public required Brush DockSurfaceBrush { get; init; }
    public required Brush DockBorderBrush { get; init; }
    public required Brush DockTopHighlightBrush { get; init; }
    public required Brush SeparatorBrush { get; init; }
    public required Brush TooltipBackgroundBrush { get; init; }
    public required Brush TooltipBorderBrush { get; init; }
    public required Brush TooltipForegroundBrush { get; init; }
    public required Brush RunningDotBrush { get; init; }
    public required double ShadowOpacity { get; init; }
}

/// <summary>
/// Tracks Windows theme (Light/Dark), Windows Transparency Effects toggle,
/// and user Appearance preferences. Raises ThemeChanged when any of them change.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private ThemeMode _configuredTheme;
    private bool _configuredReducedTransparency;
    private bool _disposed;

    public DockThemePalette CurrentPalette { get; private set; }

    public event EventHandler<DockThemePalette>? ThemeChanged;

    public ThemeService(AppearanceConfig appearance)
    {
        _configuredTheme = appearance.Theme;
        _configuredReducedTransparency = appearance.ReducedTransparency;
        CurrentPalette = BuildPalette();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void UpdateFromConfig(AppearanceConfig appearance)
    {
        _configuredTheme = appearance.Theme;
        _configuredReducedTransparency = appearance.ReducedTransparency;
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed) return;

        var next = BuildPalette();
        CurrentPalette = next;
        ThemeChanged?.Invoke(this, next);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
        {
            Refresh();
        }
    }

    private DockThemePalette BuildPalette()
    {
        bool systemDark = IsSystemDarkMode();
        bool isDark = _configuredTheme switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => systemDark
        };

        bool systemTransparencyEnabled = IsSystemTransparencyEnabled();
        bool useReducedTransparency =
            _configuredReducedTransparency
            || !systemTransparencyEnabled
            || !WindowBackdropHelper.IsAcrylicSupported;

        if (isDark)
        {
            // Dark macOS frosted glass palette
            // Acrylic tint: subtle dark frosted glass (~56% opacity)
            var acrylicTint = Color.FromArgb(0x90, 0x1C, 0x1E, 0x24);

            // Surface overlay inside DockWindow:
            // - In Acrylic mode: near-clear tint so the acrylic blur shines through cleanly.
            // - In ReducedTransparency / Win10 fallback: refined solid glass-tinted surface.
            var surfaceBrush = useReducedTransparency
                ? CreateFrozenBrush(Color.FromArgb(0xEB, 0x1E, 0x20, 0x26))
                : CreateFrozenBrush(Color.FromArgb(0x14, 0x18, 0x1A, 0x20));

            return new DockThemePalette
            {
                IsDarkMode = true,
                UseReducedTransparency = useReducedTransparency,
                AcrylicTintColor = acrylicTint,
                DockSurfaceBrush = surfaceBrush,
                DockBorderBrush = CreateFrozenBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), // ~25% translucent white
                DockTopHighlightBrush = CreateFrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
                SeparatorBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
                TooltipBackgroundBrush = CreateFrozenBrush(Color.FromArgb(0xE0, 0x20, 0x22, 0x28)),
                TooltipBorderBrush = CreateFrozenBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                TooltipForegroundBrush = CreateFrozenBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
                RunningDotBrush = CreateFrozenBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                ShadowOpacity = 0.34
            };
        }
        else
        {
            // Light macOS frosted glass palette
            // Acrylic tint: airy white frosted glass (~58% opacity)
            var acrylicTint = Color.FromArgb(0x94, 0xF4, 0xF6, 0xFA);

            var surfaceBrush = useReducedTransparency
                ? CreateFrozenBrush(Color.FromArgb(0xED, 0xF2, 0xF4, 0xF8))
                : CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));

            return new DockThemePalette
            {
                IsDarkMode = false,
                UseReducedTransparency = useReducedTransparency,
                AcrylicTintColor = acrylicTint,
                DockSurfaceBrush = surfaceBrush,
                DockBorderBrush = CreateFrozenBrush(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF)), // crisp translucent white rim
                DockTopHighlightBrush = CreateFrozenBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)),
                SeparatorBrush = CreateFrozenBrush(Color.FromArgb(0x30, 0x00, 0x00, 0x00)),
                TooltipBackgroundBrush = CreateFrozenBrush(Color.FromArgb(0xE8, 0xFA, 0xFB, 0xFD)),
                TooltipBorderBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0x00, 0x00, 0x00)),
                TooltipForegroundBrush = CreateFrozenBrush(Color.FromArgb(0xE6, 0x16, 0x18, 0x1E)),
                RunningDotBrush = CreateFrozenBrush(Color.FromArgb(0xB8, 0x1A, 0x1D, 0x24)),
                ShadowOpacity = 0.22
            };
        }
    }

    private static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
            if (key is null) return true;

            // SystemUsesLightTheme reflects taskbar/shell theme; fall back to AppsUseLightTheme.
            object? val = key.GetValue("SystemUsesLightTheme") ?? key.GetValue("AppsUseLightTheme");
            if (val is int intVal)
            {
                return intVal == 0;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not read Windows theme preference: {ex.Message}");
        }

        return true;
    }

    private static bool IsSystemTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
            if (key is null) return true;

            object? val = key.GetValue("EnableTransparency");
            if (val is int intVal)
            {
                return intVal != 0;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not read Windows transparency setting: {ex.Message}");
        }

        return true;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
