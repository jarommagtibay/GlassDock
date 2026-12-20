using System.IO;
using System.Text.Json;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Services;

/// <summary>
/// Loads and persists GlassDock configuration asynchronously to %AppData%\GlassDock\config.json.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public string ConfigFilePath { get; } = Path.Combine(Logger.AppDataDirectory, "config.json");

    public async Task<DockConfig> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(ConfigFilePath))
            {
                var defaults = CreateDefaultConfig();
                await SaveAsync(defaults, cancellationToken).ConfigureAwait(false);
                return defaults;
            }

            string json = await File.ReadAllTextAsync(ConfigFilePath, cancellationToken).ConfigureAwait(false);
            var config = JsonSerializer.Deserialize<DockConfig>(json, JsonOptions) ?? CreateDefaultConfig();

            Sanitize(config);

            if (config.PinnedApps.Count == 0)
            {
                config.PinnedApps = CreateDefaultPinnedApps();
            }

            return config;
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to load config.json; using defaults.", ex);
            return CreateDefaultConfig();
        }
    }

    public async Task SaveAsync(DockConfig config, CancellationToken cancellationToken = default)
    {
        try
        {
            Sanitize(config);
            Directory.CreateDirectory(Logger.AppDataDirectory);

            string json = JsonSerializer.Serialize(config, JsonOptions);
            string tempPath = ConfigFilePath + ".tmp";

            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to save config.json.", ex);
        }
    }

    private static void Sanitize(DockConfig config)
    {
        config.Appearance ??= new AppearanceConfig();
        config.Behavior ??= new BehaviorConfig();
        config.PinnedApps ??= [];
        config.EnabledWidgets ??= ["clock", "media"];

        config.Appearance.IconSize = Math.Clamp(config.Appearance.IconSize, 32.0, 72.0);
        config.Appearance.MagnificationScale = Math.Clamp(config.Appearance.MagnificationScale, 1.0, 2.0);
        config.Appearance.CornerRadius = Math.Clamp(config.Appearance.CornerRadius, 8.0, 36.0);
        config.Appearance.ScreenEdgeMargin = Math.Clamp(config.Appearance.ScreenEdgeMargin, 0.0, 48.0);
        config.Appearance.BlurStrength = Math.Clamp(config.Appearance.BlurStrength, 0.25, 1.5);
        config.Appearance.TintStrength = Math.Clamp(config.Appearance.TintStrength, 0.5, 1.5);
    }

    public static DockConfig CreateDefaultConfigStatic() => CreateDefaultConfig();

    private static DockConfig CreateDefaultConfig() => new()
    {
        SchemaVersion = DockConfig.CurrentSchemaVersion,
        Appearance = new AppearanceConfig
        {
            Theme = ThemeMode.System,
            GlassQuality = GlassQuality.High,
            GlassStyle = GlassStyleMode.Frosted,
            IconSize = 48.0,
            MagnificationScale = 1.6,
            IconSpacing = 6.0,
            CornerRadius = 24.0,
            ScreenEdgeMargin = 12.0,
            BlurStrength = 1.0,
            TintStrength = 1.0,
            WallpaperAdaptiveTint = true,
            UniformIconPlates = true,
            MatchWindowsAccent = true,
            CustomAccentHex = "#0A84FF",
            ReducedTransparency = false
        },
        Behavior = new BehaviorConfig
        {
            Position = DockPosition.Bottom,
            AutoHide = false,
            AutoHideDelaySeconds = 0.45,
            ReserveScreenSpace = false,
            HideWindowsTaskbar = false,
            ShowRunningDots = true,
            ShowLabels = true,
            ShowAllRunningApps = true,
            ShowOnAllMonitors = false,
            LaunchAtStartup = false,
            SettingsHotkey = "Ctrl+Alt+D"
        },
        PinnedApps = CreateDefaultPinnedApps(),
        EnabledWidgets = ["clock", "media", "quicksettings", "weather", "notes", "clipboard", "pomodoro", "sysmon"]
    };

    private static List<PinnedAppConfig> CreateDefaultPinnedApps()
    {
        string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string edgePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft", "Edge", "Application", "msedge.exe");

        if (!File.Exists(edgePath))
        {
            edgePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Microsoft", "Edge", "Application", "msedge.exe");
        }

        string terminalPath = Path.Combine(localAppData, "Microsoft", "WindowsApps", "wt.exe");
        if (!File.Exists(terminalPath))
        {
            terminalPath = Path.Combine(system32, "cmd.exe");
        }

        string settingsIconPath = Path.Combine(windir, "ImmersiveControlPanel", "SystemSettings.exe");

        var apps = new List<PinnedAppConfig>
        {
            new()
            {
                Id = "explorer",
                Name = "File Explorer",
                TargetPath = Path.Combine(windir, "explorer.exe")
            },
            new()
            {
                Id = "edge",
                Name = "Microsoft Edge",
                TargetPath = edgePath
            },
            new()
            {
                Id = "terminal",
                Name = File.Exists(Path.Combine(localAppData, "Microsoft", "WindowsApps", "wt.exe"))
                    ? "Terminal"
                    : "Command Prompt",
                TargetPath = terminalPath
            },
            new()
            {
                Id = "notepad",
                Name = "Notepad",
                TargetPath = Path.Combine(system32, "notepad.exe")
            },
            new()
            {
                Id = "calculator",
                Name = "Calculator",
                TargetPath = Path.Combine(system32, "calc.exe")
            },
            new()
            {
                Id = "settings",
                Name = "Settings",
                TargetPath = "shell:AppsFolder\\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
                IconPath = File.Exists(settingsIconPath) ? settingsIconPath : null,
                IsUwp = true
            }
        };

        return apps;
    }
}
