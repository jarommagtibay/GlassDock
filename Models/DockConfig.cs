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
public enum DockPosition
{
    Bottom,
    Left,
    Right
}

public sealed class DockConfig
{
    public int SchemaVersion { get; set; } = 1;
    public AppearanceConfig Appearance { get; set; } = new();
    public BehaviorConfig Behavior { get; set; } = new();
    public WidgetSettingsConfig Widgets { get; set; } = new();
    public List<PinnedAppConfig> PinnedApps { get; set; } = [];
    public List<string> EnabledWidgets { get; set; } = ["clock", "media"];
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

public sealed class AppearanceConfig
{
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public GlassQuality GlassQuality { get; set; } = GlassQuality.High;
    public double IconSize { get; set; } = 48.0;
    public double MagnificationScale { get; set; } = 1.6;
    public double CornerRadius { get; set; } = 24.0;
    public double ScreenEdgeMargin { get; set; } = 12.0;
    public double BlurStrength { get; set; } = 1.0;
    public double TintStrength { get; set; } = 1.0;
    public bool UniformIconPlates { get; set; } = true;
    public string CustomAccentHex { get; set; } = string.Empty;
    public bool ReducedTransparency { get; set; } = false;
}

public sealed class BehaviorConfig
{
    public DockPosition Position { get; set; } = DockPosition.Bottom;
    public bool AutoHide { get; set; } = false;
    public bool ReserveScreenSpace { get; set; } = false;
    public bool HideWindowsTaskbar { get; set; } = false;
    public bool ShowOnAllMonitors { get; set; } = false;
    public bool LaunchAtStartup { get; set; } = false;
}

public sealed class PinnedAppConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
    public string? IconPath { get; set; }
    public bool IsUwp { get; set; }
}
