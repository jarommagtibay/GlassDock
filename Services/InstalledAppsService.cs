using System.Diagnostics;
using System.IO;
using System.Text.Json;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Services;

public sealed record DiscoveredAppEntry(
    string Name,
    string TargetPath,
    DockItemType Type,
    string? CustomGlyph = null);

/// <summary>
/// Asynchronously discovers and caches installed Start Menu (.lnk) and Microsoft Store (UWP AUMID)
/// apps, plus the curated list of 16 one-click Windows shortcuts.
/// </summary>
public static class InstalledAppsService
{
    private static List<DiscoveredAppEntry>? _cachedInstalledApps;

    public static async Task<IReadOnlyList<DiscoveredAppEntry>> GetInstalledAppsAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedInstalledApps is not null)
        {
            return _cachedInstalledApps;
        }

        return await Task.Run(async () =>
        {
            var results = new List<DiscoveredAppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Start Menu shortcuts (.lnk)
            string[] dirs =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            ];

            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (string.IsNullOrWhiteSpace(name)
                            || name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Help", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (seen.Add(name))
                        {
                            results.Add(new DiscoveredAppEntry(name, file, DockItemType.ClassicApp));
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Skip inaccessible folders.
                }
            }

            // 2. Microsoft Store (UWP) apps via Get-StartApps (returns Name + AppID AUMIDs)
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"Get-StartApps | ConvertTo-Json -Compress\"",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    string json = await proc.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                    await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var el in doc.RootElement.EnumerateArray())
                            {
                                string? name = el.TryGetProperty("Name", out var n) ? n.GetString() : null;
                                string? appId = el.TryGetProperty("AppID", out var a) ? a.GetString() : null;
                                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(appId)) continue;

                                // Only keep Store/UWP AUMIDs containing '!' that aren't already in Start Menu list
                                if (appId.Contains('!') && seen.Add(name.Trim()))
                                {
                                    results.Add(new DiscoveredAppEntry(
                                        name.Trim(),
                                        $"shell:AppsFolder\\{appId.Trim()}",
                                        DockItemType.StoreApp));
                                }
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Warn($"Store app discovery skipped: {ex.Message}");
            }

            results.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
            _cachedInstalledApps = results;
            return (IReadOnlyList<DiscoveredAppEntry>)results;
        }, cancellationToken).ConfigureAwait(false);
    }

    public static IReadOnlyList<DiscoveredAppEntry> GetWindowsShortcuts()
    {
        string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string wtPath = Path.Combine(localAppData, "Microsoft", "WindowsApps", "wt.exe");
        string terminalTarget = File.Exists(wtPath) ? wtPath : Path.Combine(sys32, "cmd.exe");
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        return
        [
            new("Settings", "ms-settings:", DockItemType.ShellTarget, "glyph:\uE713"),
            new("Wi-Fi", "ms-settings:network-wifi", DockItemType.ShellTarget, "glyph:\uE701"),
            new("Bluetooth", "ms-settings:bluetooth", DockItemType.ShellTarget, "glyph:\uE702"),
            new("Display", "ms-settings:display", DockItemType.ShellTarget, "glyph:\uE7F4"),
            new("Sound", "ms-settings:sound", DockItemType.ShellTarget, "glyph:\uE767"),
            new("Apps and features", "ms-settings:appsfeatures", DockItemType.ShellTarget, "glyph:\uE74C"),
            new("Windows Update", "ms-settings:windowsupdate", DockItemType.ShellTarget, "glyph:\uE895"),
            new("Task Manager", Path.Combine(sys32, "Taskmgr.exe"), DockItemType.ClassicApp),
            new("Control Panel", Path.Combine(sys32, "control.exe"), DockItemType.ClassicApp),
            new("File Explorer", Path.Combine(windir, "explorer.exe"), DockItemType.ClassicApp),
            new("This PC", "shell:MyComputerFolder", DockItemType.ShellTarget),
            new("Downloads", downloads, DockItemType.Folder),
            new("Recycle Bin", "shell:RecycleBinFolder", DockItemType.ShellTarget),
            new("Terminal", terminalTarget, DockItemType.ClassicApp),
            new("Snipping Tool", "ms-screenclip:", DockItemType.ShellTarget, "glyph:\uE8C6"),
            new("Calculator", Path.Combine(sys32, "calc.exe"), DockItemType.ClassicApp)
        ];
    }
}
