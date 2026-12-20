using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlassDock.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThemeMode
{
    System,
    Light,
    Dark
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GlassQuality
{
    High,
    Medium,
    Low
}

[JsonConverter(typeof(GlassStyleModeJsonConverter))]
public enum GlassStyleMode
{
    LiquidGlass
}

/// <summary>
/// Safely migrates legacy GlassStyle JSON values ("Frosted", "Solid", "Clear", or integers)
/// into LiquidGlass without ever throwing on old configs.
/// </summary>
public sealed class GlassStyleModeJsonConverter : JsonConverter<GlassStyleMode>
{
    public override GlassStyleMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            _ = reader.GetString();
            return GlassStyleMode.LiquidGlass;
        }
        if (reader.TokenType == JsonTokenType.Number)
        {
            _ = reader.TryGetInt32(out _);
            return GlassStyleMode.LiquidGlass;
        }
        return GlassStyleMode.LiquidGlass;
    }

    public override void Write(Utf8JsonWriter writer, GlassStyleMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(nameof(GlassStyleMode.LiquidGlass));
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DockPosition
{
    Bottom,
    Left,
    Right
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SearchActionMode
{
    QuickLauncher,
    WindowsSearch
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GlassTintMode
{
    Neutral,
    FollowAccent,
    Custom
}

public enum PerformanceMode
{
    Auto,
    AlwaysSmooth,
    BatterySaver
}

public enum ReservedSpaceMode
{
    MatchWindowsTaskbar,
    FitDock,
    Custom
}

public enum TrayIconVisibility
{
    KeepInFlyout,
    ShowInBar,
    Hide
}

public sealed class TrayIconPreference
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public TrayIconVisibility Visibility { get; set; } = TrayIconVisibility.KeepInFlyout;
}

public sealed class MonitorTaskbarMetric
{
    public string MonitorKey { get; set; } = string.Empty;
    public int ThicknessPx { get; set; } = 48;
    public double DpiScale { get; set; } = 1.0;
    public DockPosition Edge { get; set; } = DockPosition.Bottom;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DockItemType
{
    ClassicApp,
    StoreApp,
    Folder,
    File,
    Website,
    ShellTarget
}

public sealed class DockConfig
{
    public const int CurrentSchemaVersion = 6;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public AppearanceConfig Appearance { get; set; } = new();
    public BehaviorConfig Behavior { get; set; } = new();
    public WidgetSettingsConfig Widgets { get; set; } = new();
    public SettingsWindowConfig SettingsWindow { get; set; } = new();
    public List<PinnedAppConfig> PinnedApps { get; set; } = [];
    public List<string> EnabledWidgets { get; set; } = ["clock", "quicksettings", "media"];
}

public sealed class SettingsWindowConfig
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 832.0;
    public double Height { get; set; } = 586.0;
    public string LastPage { get; set; } = "Items";
}

public sealed class AppearanceConfig
{
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public GlassQuality GlassQuality { get; set; } = GlassQuality.High;
    public GlassStyleMode GlassStyle { get; set; } = GlassStyleMode.LiquidGlass;
    public double IconSize { get; set; } = 48.0;
    public double MagnificationScale { get; set; } = 1.6;
    public double IconSpacing { get; set; } = 6.0;
    public double CornerRadius { get; set; } = 24.0;
    public double ScreenEdgeMargin { get; set; } = 12.0;
    public double BlurStrength { get; set; } = 1.0;
    public double TintStrength { get; set; } = 1.0;
    // Neutral glassmorphism & Liquid Glass optical tuning
    public GlassTintMode GlassTint { get; set; } = GlassTintMode.Neutral;
    public string CustomGlassTintHex { get; set; } = "#FFFFFF";
    public double GlassTransparency { get; set; } = 0.12;     // 0.0 - 0.60 (0% - 60%)
    public double GlassFrost { get; set; } = 6.0;             // 0.0 - 16.0 px (GPU BlurEffect)
    public double LiquidRefraction { get; set; } = 1.15;      // 0.0 - 2.0
    public double LiquidEdgeThickness { get; set; } = 0.45;   // 0.15 - 0.75 (fraction of half-height)
    public double LiquidClarity { get; set; } = 1.2;          // 0.0 - 3.0 px
    public double LiquidTint { get; set; } = 0.10;            // legacy alias kept in sync
    public double LiquidHighlight { get; set; } = 1.0;        // 0.0 - 2.0 (rim lights + Fresnel)
    public bool WallpaperAdaptiveTint { get; set; } = false;
    public bool UniformIconPlates { get; set; } = false;
    public bool MatchWindowsAccent { get; set; } = false;
    public string CustomAccentHex { get; set; } = "#0A84FF";
    public bool ShowInScreenshots { get; set; } = true;
    public bool ReducedTransparency { get; set; } = false;
    public PerformanceMode Performance { get; set; } = PerformanceMode.Auto;
}

public sealed class BehaviorConfig
{
    public DockPosition Position { get; set; } = DockPosition.Bottom;
    public bool AutoHide { get; set; } = false;
    public double AutoHideDelaySeconds { get; set; } = 0.45;
    public bool ReserveScreenSpace { get; set; } = true;
    public ReservedSpaceMode ReservedSpaceMode { get; set; } = ReservedSpaceMode.MatchWindowsTaskbar;
    public double CustomReservedSpaceDips { get; set; } = 48.0;
    public bool AutoFitIconSize { get; set; } = true;
    public List<MonitorTaskbarMetric> MonitorTaskbarMetrics { get; set; } = [];
    public bool HideWindowsTaskbar { get; set; } = true;
    public bool ShowRunningDots { get; set; } = true;
    public bool ShowLabels { get; set; } = true;
    public bool ShowAllRunningApps { get; set; } = true;
    public bool ShowOnAllMonitors { get; set; } = false;
    public bool LaunchAtStartup { get; set; } = true;
    public bool ShowSearchButton { get; set; } = true;
    public SearchActionMode SearchAction { get; set; } = SearchActionMode.QuickLauncher;
    public bool ShowTaskViewButton { get; set; } = false;
    public bool ShowNotificationCenterButton { get; set; } = false;
    public bool ShowTrayButton { get; set; } = false;
    public List<TrayIconPreference> TrayIconPreferences { get; set; } = [];
    public bool ExperimentalGenieEffect { get; set; } = false;
    public string SettingsHotkey { get; set; } = "Ctrl+Alt+D";
}

public sealed class WidgetSettingsConfig
{
    public string WeatherLocation { get; set; } = string.Empty;
    public double? WeatherLatitude { get; set; }
    public double? WeatherLongitude { get; set; }
    public bool UseFahrenheit { get; set; } = false;
    public int PomodoroWorkMinutes { get; set; } = 25;
    public int PomodoroBreakMinutes { get; set; } = 5;
    public string SpotifyClientId { get; set; } = string.Empty;
    public bool Use24HourClock { get; set; } = false;
}

/// <summary>
/// Persisted dock item schema supporting ClassicApp (.exe/.lnk), StoreApp (AUMID),
/// Folder, File, Website URL, and ShellTarget (ms-settings:..., shell:...).
/// </summary>
public sealed class PinnedAppConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DockItemType Type { get; set; } = DockItemType.ClassicApp;
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? IconPath { get; set; }
    public string? CustomIcon { get; set; } // File path (.png/.ico/.svg) or "glyph:\uE713"
    public bool RunAsAdmin { get; set; }
    public bool OpenNewInstance { get; set; }
    public bool Visible { get; set; } = true;
    public string Source { get; set; } = string.Empty; // Must be "user" to survive auto-seed cleanup
    public bool IsUwp { get; set; } // Kept for v1 config migration compatibility
}
