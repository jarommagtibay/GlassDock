using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Views.Controls;

namespace GlassDock.Services;

/// <summary>
/// Central observable settings store (INotifyPropertyChanged) with:
/// - Schema versioning & v1 -> v2 migration
/// - 500ms debounced atomic writes (temp file -> replace)
/// - Last-known-good config.backup.json + automatic corruption recovery with quiet toast
/// - Strict min/max validation and Export / Import / Reset / Undo snapshot support
/// </summary>
public sealed class SettingsService : INotifyPropertyChanged, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _recovering;

    public SettingsService(string? directory = null)
    {
        directory ??= Logger.AppDataDirectory;
        ConfigFilePath = Path.Combine(directory, "config.json");
        BackupFilePath = Path.Combine(directory, "config.backup.json");
        _timer.Tick += (_, _) => _ = SaveImmediateAsync();
    }

    private void Apply(DockConfig source)
    {
        // Docks, launchers and widgets retain this root for their entire lifetime.
        Current.SchemaVersion = source.SchemaVersion;
        Current.Appearance = source.Appearance;
        Current.Behavior = source.Behavior;
        Current.Widgets = source.Widgets;
        Current.SettingsWindow = source.SettingsWindow;
        Current.PinnedApps = source.PinnedApps;
        Current.EnabledWidgets = source.EnabledWidgets;
    }
    private bool _disposed;

    public string ConfigFilePath { get; }
    public string BackupFilePath { get; }

    public DockConfig Current { get; private set; } = ConfigService.CreateDefaultConfigStatic();
    public bool IsFirstRun { get; private set; }
    public bool WasRecoveredFromCorruption { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler<string>? SettingsChanged;

    public async Task<DockConfig> LoadAsync(CancellationToken cancellationToken = default)
    {
        WasRecoveredFromCorruption = false;
        IsFirstRun = !File.Exists(ConfigFilePath);

        // 1. Primary config.json
        if (File.Exists(ConfigFilePath) || File.Exists(BackupFilePath))
        {
            if (await TryLoadFileAsync(ConfigFilePath, cancellationToken) is { } loaded)
            {
                bool migrated = MigrateAndValidate(loaded);
                Apply(loaded);
                if (migrated)
                {
                    await SaveImmediateAsync(cancellationToken);
                }
                else
                {
                    await WriteBackupCopyAsync(cancellationToken);
                }
                NotifyChanged(nameof(Current));
                return Current;
            }

            // 2. Primary corrupted -> try config.backup.json
            Logger.Warn("config.json appears corrupted; attempting recovery from config.backup.json.");
            WasRecoveredFromCorruption = true;
            _recovering = true;

            if (File.Exists(BackupFilePath)
                && await TryLoadFileAsync(BackupFilePath, cancellationToken) is { } backup)
            {
                MigrateAndValidate(backup);
                Apply(backup);
                await SaveImmediateAsync(cancellationToken);
                NotifyChanged(nameof(Current));
                return Current;
            }

            // 3. Backup missing/corrupted -> reset cleanly to defaults
            Logger.Warn("Backup unavailable; resetting to default settings.");
            Apply(ConfigService.CreateDefaultConfigStatic());
            MigrateAndValidate(Current);
            await SaveImmediateAsync(cancellationToken);
            NotifyChanged(nameof(Current));
            return Current;
        }

        // First run: seed defaults
        Apply(ConfigService.CreateDefaultConfigStatic());
        MigrateAndValidate(Current);
        await SaveImmediateAsync(cancellationToken);
        NotifyChanged(nameof(Current));
        return Current;
    }

    public void NotifySettingChanged(string category = "All", bool saveNow = false)
    {
        MigrateAndValidate(Current);
        NotifyChanged(nameof(Current));
        SettingsChanged?.Invoke(this, category);

        if (saveNow)
        {
            _ = SaveImmediateAsync();
        }
        else
        {
            ScheduleDebouncedSave();
        }
    }

    public void ScheduleDebouncedSave()
    {
        if (_disposed) return;

        _timer.Stop();
        _timer.Start();
    }

    public async Task SaveImmediateAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        _timer.Stop();
        string json = SerializeSnapshot();
        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigFilePath)!);
            string tempPath = ConfigFilePath + ".tmp";

            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            if (!_recovering && File.Exists(ConfigFilePath))
                File.Replace(tempPath, ConfigFilePath, BackupFilePath);
            else
                File.Move(tempPath, ConfigFilePath, overwrite: true);
            _recovering = false;
        }
        catch (OperationCanceledException)
        {
            // Ignore cancel.
        }
        catch (Exception ex)
        {
            Logger.Error("Failed saving config.json atomically.", ex);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public string SerializeSnapshot() => JsonSerializer.Serialize(Current, JsonOptions);

    public async Task<bool> RestoreSnapshotAsync(string json)
    {
        try
        {
            var parsed = Parse(json);
            if (parsed is null) return false;

            MigrateAndValidate(parsed);
            Apply(parsed);
            await SaveImmediateAsync();

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                NotifyChanged(nameof(Current));
                SettingsChanged?.Invoke(this, "All");
            });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Failed restoring settings snapshot.", ex);
            return false;
        }
    }

    public async Task ExportToFileAsync(string destinationPath)
    {
        string json = SerializeSnapshot();
        await File.WriteAllTextAsync(destinationPath, json);
    }

    public async Task<bool> ImportFromFileAsync(string sourcePath)
    {
        try
        {
            string json = await File.ReadAllTextAsync(sourcePath);
            return await RestoreSnapshotAsync(json);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed importing settings from '{sourcePath}'.", ex);
            return false;
        }
    }

    public async Task ResetToDefaultsAsync()
    {
        Apply(ConfigService.CreateDefaultConfigStatic());
        MigrateAndValidate(Current);
        await SaveImmediateAsync();

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            NotifyChanged(nameof(Current));
            SettingsChanged?.Invoke(this, "All");
        });
    }

    /// <summary>
    /// Shows a quiet, non-intrusive glass toast when config recovery occurs.
    /// </summary>
    public static void ShowQuietToast(string message)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var label = new TextBlock
                {
                    Text = message,
                    FontSize = 13,
                    FontWeight = FontWeights.Medium
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

                var toast = new Window
                {
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ShowInTaskbar = false,
                    Topmost = true,
                    ShowActivated = false,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    Content = new Grid
                    {
                        Margin = new Thickness(24),
                        Children =
                        {
                            new GlassPanel
                            {
                                CornerRadius = new CornerRadius(14),
                                Padding = new Thickness(16, 10, 16, 10),
                                Content = label
                            }
                        }
                    }
                };

                toast.Loaded += (_, _) =>
                {
                    var work = SystemParameters.WorkArea;
                    toast.Left = work.Left + ((work.Width - toast.ActualWidth) / 2.0);
                    toast.Top = work.Bottom - toast.ActualHeight - 92;
                };

                toast.MouseLeftButtonUp += (_, _) => toast.Close();
                toast.Show();

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    if (toast.IsLoaded) toast.Close();
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not display toast: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Shows a quiet glass toast with an interactive action button (e.g. "Open Settings").
    /// </summary>
    public static void ShowActionToast(string message, string actionText, Action onAction)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var label = new TextBlock
                {
                    Text = message,
                    FontSize = 12.5,
                    FontWeight = FontWeights.Medium,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 360,
                    VerticalAlignment = VerticalAlignment.Center
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

                var actionBtn = new Button
                {
                    Content = actionText,
                    Margin = new Thickness(14, 0, 0, 0),
                    Padding = new Thickness(12, 6, 12, 6),
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                actionBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPillButtonStyle");

                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(label);
                row.Children.Add(actionBtn);

                var toast = new Window
                {
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ShowInTaskbar = false,
                    Topmost = true,
                    ShowActivated = false,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    Content = new Grid
                    {
                        Margin = new Thickness(24),
                        Children =
                        {
                            new GlassPanel
                            {
                                CornerRadius = new CornerRadius(14),
                                Padding = new Thickness(16, 10, 12, 10),
                                Content = row
                            }
                        }
                    }
                };

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7.0) };
                actionBtn.Click += (_, _) =>
                {
                    timer.Stop();
                    if (toast.IsLoaded) toast.Close();
                    try { onAction(); }
                    catch (Exception ex) { Logger.Warn($"Toast action failed: {ex.Message}"); }
                };

                toast.Loaded += (_, _) =>
                {
                    var work = SystemParameters.WorkArea;
                    toast.Left = work.Left + ((work.Width - toast.ActualWidth) / 2.0);
                    toast.Top = work.Bottom - toast.ActualHeight - 92;
                };

                toast.Show();

                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    if (toast.IsLoaded) toast.Close();
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not display action toast: {ex.Message}");
            }
        });
    }

    private static DockConfig? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.EnumerateObject().Any(p =>
            p.Name.Equals("PinnedApps", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Array))
            return null;
        var value = root.Deserialize<DockConfig>(JsonOptions);
        if (value is null || value.SchemaVersion is < 1 or > DockConfig.CurrentSchemaVersion ||
            value.PinnedApps.Any(p => p == null || string.IsNullOrWhiteSpace(p.TargetPath))) return null;
        return value;
    }

    private async Task<DockConfig?> TryLoadFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            string json = await File.ReadAllTextAsync(path, cancellationToken);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return Parse(json);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed parsing '{path}': {ex.Message}");
            return null;
        }
    }

    private async Task WriteBackupCopyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (File.Exists(ConfigFilePath) && !File.Exists(BackupFilePath))
            {
                await Task.Run(() => File.Copy(ConfigFilePath, BackupFilePath, overwrite: true), cancellationToken);
            }
        }
        catch
        {
            // Ignore.
        }
    }

    /// <summary>
    /// Migrates v1 schemas to v2 and enforces safe min/max ranges on every property.
    /// Returns true if a migration change occurred.
    /// </summary>
    public static bool MigrateAndValidate(DockConfig config)
    {
        bool migrated = false;

        config.Appearance ??= new AppearanceConfig();
        config.Behavior ??= new BehaviorConfig();
        config.Widgets ??= new WidgetSettingsConfig();
        config.SettingsWindow ??= new SettingsWindowConfig();
        config.PinnedApps ??= [];
        config.EnabledWidgets ??= ["clock", "media"];

        if (config.SchemaVersion < DockConfig.CurrentSchemaVersion)
        {
            if (config.SchemaVersion < 2)
            {
                foreach (var app in config.PinnedApps)
                {
                    app.Visible = true;
                    app.Type = InferItemType(app.TargetPath, app.IsUwp);
                }

                if (string.IsNullOrWhiteSpace(config.Appearance.CustomAccentHex))
                {
                    config.Appearance.MatchWindowsAccent = true;
                    config.Appearance.CustomAccentHex = "#0A84FF";
                }

                if (string.IsNullOrWhiteSpace(config.Behavior.SettingsHotkey))
                {
                    config.Behavior.SettingsHotkey = "Ctrl+Alt+D";
                }
            }

            if (config.SchemaVersion < 4)
            {
                // Schema v4: Liquid Glass is the only style; clear legacy Frosted/Solid/ReducedTransparency flags
                config.Appearance.GlassStyle = GlassStyleMode.LiquidGlass;
                config.Appearance.GlassQuality = GlassQuality.High;
                config.Appearance.ReducedTransparency = false;
            }

            if (config.SchemaVersion < 5)
            {
                // Schema v5: Neutral glassmorphism + selection-only plates (no always-visible boxes)
                config.Appearance.UniformIconPlates = false;
                config.Appearance.GlassTint = GlassTintMode.Neutral;
                config.Appearance.MatchWindowsAccent = false;
                config.Appearance.WallpaperAdaptiveTint = false;
            }

            if (config.SchemaVersion < 6)
            {
                // Schema v6: Per-monitor native taskbar thickness matching + auto-fit icon sizing
                config.Behavior.ReservedSpaceMode = ReservedSpaceMode.MatchWindowsTaskbar;
                config.Behavior.CustomReservedSpaceDips = 48.0;
                config.Behavior.AutoFitIconSize = true;
                config.Behavior.MonitorTaskbarMetrics ??= [];
            }

            config.SchemaVersion = DockConfig.CurrentSchemaVersion;
            migrated = true;
        }

        // Enforce Liquid Glass invariants even on manual JSON edits
        config.Appearance.GlassStyle = GlassStyleMode.LiquidGlass;
        config.Appearance.GlassQuality = GlassQuality.High;
        config.Appearance.ReducedTransparency = false;

        // User-created duplicates may share paths and arguments. Identity is the pin ID.
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in config.PinnedApps)
        {
            if (string.IsNullOrWhiteSpace(pin.Source)) { pin.Source = "user"; migrated = true; }
            if (string.IsNullOrWhiteSpace(pin.Id) || !ids.Add(pin.Id))
            {
                pin.Id = Guid.NewGuid().ToString("N");
                ids.Add(pin.Id);
                migrated = true;
            }
        }
        config.PinnedApps.RemoveAll(p => !"user".Equals(p.Source, StringComparison.OrdinalIgnoreCase));
        config.EnabledWidgets = config.EnabledWidgets.Where(w => !string.IsNullOrWhiteSpace(w))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // Strict min/max validation
        config.Appearance.IconSize = Math.Clamp(config.Appearance.IconSize, 28.0, 72.0);
        config.Appearance.MagnificationScale = Math.Clamp(config.Appearance.MagnificationScale, 1.0, 2.0);
        config.Appearance.IconSpacing = Math.Clamp(config.Appearance.IconSpacing, 2.0, 14.0);
        config.Appearance.CornerRadius = Math.Clamp(config.Appearance.CornerRadius, 8.0, 32.0);
        config.Appearance.ScreenEdgeMargin = Math.Clamp(config.Appearance.ScreenEdgeMargin, 0.0, 48.0);
        config.Appearance.BlurStrength = Math.Clamp(config.Appearance.BlurStrength, 0.25, 1.5);
        config.Appearance.TintStrength = Math.Clamp(config.Appearance.TintStrength, 0.5, 1.5);
        config.Appearance.GlassTransparency = Math.Clamp(config.Appearance.GlassTransparency, 0.0, 0.60);
        config.Appearance.GlassFrost = Math.Clamp(config.Appearance.GlassFrost, 0.0, 16.0);
        config.Appearance.LiquidRefraction = Math.Clamp(config.Appearance.LiquidRefraction, 0.0, 2.0);
        config.Appearance.LiquidEdgeThickness = Math.Clamp(config.Appearance.LiquidEdgeThickness, 0.15, 0.75);
        config.Appearance.LiquidClarity = Math.Clamp(config.Appearance.LiquidClarity, 0.0, 3.0);
        config.Appearance.LiquidTint = Math.Clamp(config.Appearance.LiquidTint, 0.0, 0.60);
        config.Appearance.LiquidHighlight = Math.Clamp(config.Appearance.LiquidHighlight, 0.0, 2.0);
        if (string.IsNullOrWhiteSpace(config.Appearance.CustomGlassTintHex))
        {
            config.Appearance.CustomGlassTintHex = "#FFFFFF";
        }

        config.Behavior.AutoHideDelaySeconds = Math.Clamp(config.Behavior.AutoHideDelaySeconds, 0.0, 1.0);
        config.Behavior.CustomReservedSpaceDips = Math.Clamp(config.Behavior.CustomReservedSpaceDips, 32.0, 120.0);
        config.Behavior.MonitorTaskbarMetrics ??= [];
        config.Behavior.TrayIconPreferences ??= [];
        foreach (var m in config.Behavior.MonitorTaskbarMetrics)
        {
            m.ThicknessPx = Math.Clamp(m.ThicknessPx, 24, 320);
            m.DpiScale = Math.Clamp(m.DpiScale, 0.75, 4.0);
        }
        if (string.IsNullOrWhiteSpace(config.Behavior.SettingsHotkey))
        {
            config.Behavior.SettingsHotkey = "Ctrl+Alt+D";
        }

        config.Widgets.PomodoroWorkMinutes = Math.Clamp(config.Widgets.PomodoroWorkMinutes, 1, 120);
        config.Widgets.PomodoroBreakMinutes = Math.Clamp(config.Widgets.PomodoroBreakMinutes, 1, 60);

        config.SettingsWindow.Width = Math.Clamp(config.SettingsWindow.Width, 720.0, 1400.0);
        config.SettingsWindow.Height = Math.Clamp(config.SettingsWindow.Height, 500.0, 980.0);
        if (config.SettingsWindow.LastPage is not ("Items" or "Look" or "Dock" or "Widgets" or "Tray" or "About"))
        {
            config.SettingsWindow.LastPage = "Items";
        }

        foreach (var item in config.PinnedApps)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.Name ??= string.Empty;
            item.TargetPath ??= string.Empty;
        }

        return migrated;
    }

    /// <summary>
    /// Validates saved Settings window bounds against all currently connected monitors.
    /// Returns UseSavedPosition=false if the saved rect is missing or no longer on a connected monitor.
    /// </summary>
    internal static (bool UseSavedPosition, double Left, double Top, double Width, double Height) ValidateSettingsWindowBounds(
        SettingsWindowConfig saved,
        IReadOnlyList<NativeMethods.RECT> monitorWorkAreasPx,
        double dpiX,
        double dpiY)
    {
        double w = Math.Clamp(saved.Width, 720.0, 1400.0);
        double h = Math.Clamp(saved.Height, 500.0, 980.0);

        if (!saved.Left.HasValue || !saved.Top.HasValue
            || double.IsNaN(saved.Left.Value) || double.IsNaN(saved.Top.Value)
            || monitorWorkAreasPx.Count == 0)
        {
            return (false, 0, 0, w, h);
        }

        double scaleX = dpiX > 0 ? dpiX : 1.0;
        double scaleY = dpiY > 0 ? dpiY : 1.0;

        int winLeftPx = (int)Math.Round(saved.Left.Value * scaleX);
        int winTopPx = (int)Math.Round(saved.Top.Value * scaleY);
        int winRightPx = winLeftPx + (int)Math.Round(w * scaleX);
        int winBottomPx = winTopPx + (int)Math.Round(h * scaleY);

        foreach (var mon in monitorWorkAreasPx)
        {
            int interW = Math.Min(winRightPx, mon.Right) - Math.Max(winLeftPx, mon.Left);
            int interH = Math.Min(winBottomPx, mon.Bottom) - Math.Max(winTopPx, mon.Top);
            // Require at least 160x100 physical px visible inside a connected monitor's work area
            if (interW >= 160 && interH >= 100)
            {
                double maxW = Math.Max(720.0, (mon.Width / scaleX) + 72.0);
                double maxH = Math.Max(500.0, (mon.Height / scaleY) + 66.0);
                return (true, saved.Left.Value, saved.Top.Value, Math.Min(w, maxW), Math.Min(h, maxH));
            }
        }

        return (false, 0, 0, w, h);
    }

    public static DockItemType InferItemType(string? target, bool isUwpFlag = false)
    {
        if (string.IsNullOrWhiteSpace(target)) return DockItemType.ClassicApp;
        string t = target.Trim();

        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return DockItemType.Website;
        }

        if (isUwpFlag || t.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
        {
            return DockItemType.StoreApp;
        }

        if (t.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return DockItemType.ShellTarget;
        }

        string expanded = Environment.ExpandEnvironmentVariables(t);
        if (Directory.Exists(expanded))
        {
            return DockItemType.Folder;
        }

        string ext = Path.GetExtension(expanded);
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return DockItemType.ClassicApp;
        }

        return File.Exists(expanded) ? DockItemType.File : DockItemType.ClassicApp;
    }

    private void NotifyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (_disposed) return;
        if (_timer.IsEnabled) SaveImmediateAsync().GetAwaiter().GetResult();
        _disposed = true;
        _saveGate.Wait();
        _saveGate.Release();
    }
}
