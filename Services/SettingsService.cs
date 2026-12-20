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
    private CancellationTokenSource? _debounceCts;
    private bool _disposed;

    public string ConfigFilePath { get; } = Path.Combine(Logger.AppDataDirectory, "config.json");
    public string BackupFilePath { get; } = Path.Combine(Logger.AppDataDirectory, "config.backup.json");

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
        if (File.Exists(ConfigFilePath))
        {
            if (await TryLoadFileAsync(ConfigFilePath, cancellationToken).ConfigureAwait(false) is { } loaded)
            {
                bool migrated = MigrateAndValidate(loaded);
                Current = loaded;
                if (migrated)
                {
                    await SaveImmediateAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await WriteBackupCopyAsync(cancellationToken).ConfigureAwait(false);
                }
                NotifyChanged(nameof(Current));
                return Current;
            }

            // 2. Primary corrupted -> try config.backup.json
            Logger.Warn("config.json appears corrupted; attempting recovery from config.backup.json.");
            WasRecoveredFromCorruption = true;

            if (File.Exists(BackupFilePath)
                && await TryLoadFileAsync(BackupFilePath, cancellationToken).ConfigureAwait(false) is { } backup)
            {
                MigrateAndValidate(backup);
                Current = backup;
                await SaveImmediateAsync(cancellationToken).ConfigureAwait(false);
                NotifyChanged(nameof(Current));
                return Current;
            }

            // 3. Backup missing/corrupted -> reset cleanly to defaults
            Logger.Warn("Backup unavailable; resetting to default settings.");
            Current = ConfigService.CreateDefaultConfigStatic();
            MigrateAndValidate(Current);
            await SaveImmediateAsync(cancellationToken).ConfigureAwait(false);
            NotifyChanged(nameof(Current));
            return Current;
        }

        // First run: seed defaults
        Current = ConfigService.CreateDefaultConfigStatic();
        MigrateAndValidate(Current);
        await SaveImmediateAsync(cancellationToken).ConfigureAwait(false);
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

        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, cts.Token).ConfigureAwait(false);
                await SaveImmediateAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Debounced by newer edit.
            }
        });
    }

    public async Task SaveImmediateAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;

        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            MigrateAndValidate(Current);
            Directory.CreateDirectory(Logger.AppDataDirectory);

            // Preserve last good config in config.backup.json before replacing
            if (File.Exists(ConfigFilePath))
            {
                try
                {
                    File.Copy(ConfigFilePath, BackupFilePath, overwrite: true);
                }
                catch
                {
                    // Best-effort backup.
                }
            }

            string json = JsonSerializer.Serialize(Current, JsonOptions);
            string tempPath = ConfigFilePath + ".tmp";

            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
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
            var parsed = JsonSerializer.Deserialize<DockConfig>(json, JsonOptions);
            if (parsed is null) return false;

            MigrateAndValidate(parsed);
            Current = parsed;
            await SaveImmediateAsync().ConfigureAwait(false);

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
        await File.WriteAllTextAsync(destinationPath, json).ConfigureAwait(false);
    }

    public async Task<bool> ImportFromFileAsync(string sourcePath)
    {
        try
        {
            string json = await File.ReadAllTextAsync(sourcePath).ConfigureAwait(false);
            return await RestoreSnapshotAsync(json).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed importing settings from '{sourcePath}'.", ex);
            return false;
        }
    }

    public async Task ResetToDefaultsAsync()
    {
        Current = ConfigService.CreateDefaultConfigStatic();
        MigrateAndValidate(Current);
        await SaveImmediateAsync().ConfigureAwait(false);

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

    private async Task<DockConfig?> TryLoadFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            string json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize<DockConfig>(json, JsonOptions);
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
                await Task.Run(() => File.Copy(ConfigFilePath, BackupFilePath, overwrite: true), cancellationToken)
                    .ConfigureAwait(false);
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

                config.Appearance.GlassStyle = config.Appearance.GlassQuality switch
                {
                    GlassQuality.Low => GlassStyleMode.Solid,
                    _ => GlassStyleMode.Frosted
                };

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

            config.SchemaVersion = DockConfig.CurrentSchemaVersion;
            migrated = true;
        }

        // Strict config cleanup: drop any auto-seeded entries missing source == "user" and remove duplicates
        int removedAuto = 0;
        int removedDupes = 0;
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<PinnedAppConfig>(config.PinnedApps.Count);

        foreach (var item in config.PinnedApps)
        {
            if (!string.Equals(item.Source, "user", StringComparison.OrdinalIgnoreCase))
            {
                removedAuto++;
                continue;
            }

            string normTarget = (item.TargetPath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(normTarget) || !seenTargets.Add(normTarget))
            {
                removedDupes++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.Name ??= string.Empty;
            item.TargetPath = normTarget;
            cleaned.Add(item);
        }

        if (removedAuto > 0 || removedDupes > 0)
        {
            config.PinnedApps = cleaned;
            migrated = true;
            Logger.Info($"Config cleanup: removed {removedAuto} auto-seeded item(s) and {removedDupes} duplicate(s).");
        }

        // Strict min/max validation
        config.Appearance.IconSize = Math.Clamp(config.Appearance.IconSize, 32.0, 72.0);
        config.Appearance.MagnificationScale = Math.Clamp(config.Appearance.MagnificationScale, 1.0, 2.0);
        config.Appearance.IconSpacing = Math.Clamp(config.Appearance.IconSpacing, 2.0, 14.0);
        config.Appearance.CornerRadius = Math.Clamp(config.Appearance.CornerRadius, 8.0, 32.0);
        config.Appearance.ScreenEdgeMargin = Math.Clamp(config.Appearance.ScreenEdgeMargin, 0.0, 48.0);
        config.Appearance.BlurStrength = Math.Clamp(config.Appearance.BlurStrength, 0.25, 1.5);
        config.Appearance.TintStrength = Math.Clamp(config.Appearance.TintStrength, 0.5, 1.5);

        config.Behavior.AutoHideDelaySeconds = Math.Clamp(config.Behavior.AutoHideDelaySeconds, 0.0, 1.0);
        if (string.IsNullOrWhiteSpace(config.Behavior.SettingsHotkey))
        {
            config.Behavior.SettingsHotkey = "Ctrl+Alt+D";
        }

        config.Widgets.PomodoroWorkMinutes = Math.Clamp(config.Widgets.PomodoroWorkMinutes, 1, 120);
        config.Widgets.PomodoroBreakMinutes = Math.Clamp(config.Widgets.PomodoroBreakMinutes, 1, 60);

        foreach (var item in config.PinnedApps)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.Name ??= string.Empty;
            item.TargetPath ??= string.Empty;
        }

        return migrated;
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
        _disposed = true;
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _saveGate.Dispose();
    }
}
