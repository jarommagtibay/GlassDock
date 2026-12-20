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

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GlassStyleMode
{
    Clear,
    Frosted,
    Solid
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DockPosition
{
    Bottom,
    Left,
    Right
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
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public AppearanceConfig Appearance { get; set; } = new();
    public BehaviorConfig Behavior { get; set; } = new();
    public WidgetSettingsConfig Widgets { get; set; } = new();
    public List<PinnedAppConfig> PinnedApps { get; set; } = [];
    public List<string> EnabledWidgets { get; set; } = ["clock", "media"];
}

public sealed class AppearanceConfig
{
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public GlassQuality GlassQuality { get; set; } = GlassQuality.High;
    public GlassStyleMode GlassStyle { get; set; } = GlassStyleMode.Frosted;
    public double IconSize { get; set; } = 48.0;
    public double MagnificationScale { get; set; } = 1.6;
    public double IconSpacing { get; set; } = 6.0;
    public double CornerRadius { get; set; } = 24.0;
    public double ScreenEdgeMargin { get; set; } = 12.0;
    public double BlurStrength { get; set; } = 1.0;
    public double TintStrength { get; set; } = 1.0;
    public bool WallpaperAdaptiveTint { get; set; } = true;
    public bool UniformIconPlates { get; set; } = true;
    public bool MatchWindowsAccent { get; set; } = true;
    public string CustomAccentHex { get; set; } = "#0A84FF";
    public bool ReducedTransparency { get; set; } = false;
}

public sealed class BehaviorConfig
{
    public DockPosition Position { get; set; } = DockPosition.Bottom;
    public bool AutoHide { get; set; } = false;
    public double AutoHideDelaySeconds { get; set; } = 0.45;
    public bool ReserveScreenSpace { get; set; } = false;
    public bool HideWindowsTaskbar { get; set; } = false;
    public bool ShowRunningDots { get; set; } = true;
    public bool ShowLabels { get; set; } = true;
    public bool ShowAllRunningApps { get; set; } = true;
    public bool ShowOnAllMonitors { get; set; } = false;
    public bool LaunchAtStartup { get; set; } = false;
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
