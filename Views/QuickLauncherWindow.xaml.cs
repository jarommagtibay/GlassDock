using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Services;

namespace GlassDock.Views;

public sealed class LauncherResultItem
{
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Category { get; init; }
    public string? Path { get; init; }
    public string? MathResult { get; init; }
    public ImageSource? Icon { get; set; }
}

/// <summary>
/// Spotlight-style centered glass Quick Launcher triggered by Alt+Space.
/// Searches pinned apps, Start Menu shortcuts, user files (Desktop/Documents/Downloads),
/// and evaluates math expressions safely in real time.
/// </summary>
public partial class QuickLauncherWindow : Window
{
    private readonly DockConfig _config;
    private readonly IconCacheService _iconCache;
    private readonly ObservableCollection<LauncherResultItem> _results = [];
    private readonly DesktopBackdropCaptureService _searchLiquidCapture;
    private readonly DesktopBackdropCaptureService _resultsLiquidCapture;

    private List<(string Name, string Path, string Category)>? _cachedIndex;
    private CancellationTokenSource? _searchCts;

    public QuickLauncherWindow(DockConfig config, IconCacheService iconCache)
    {
        _config = config;
        _iconCache = iconCache;

        InitializeComponent();
        ResultsList.ItemsSource = _results;

        _searchLiquidCapture = new DesktopBackdropCaptureService(this, () => GetPanelRectPx(SearchGlassPanel), freezeOnOpenMode: true);
        _searchLiquidCapture.FrameUpdated += f => ApplyLiquidFrame(SearchGlassPanel, f);
        _searchLiquidCapture.CaptureFailed += _ => SearchGlassPanel.DisableLiquidGlass();

        _resultsLiquidCapture = new DesktopBackdropCaptureService(this, () => GetPanelRectPx(ResultsGlassPanel), freezeOnOpenMode: true);
        _resultsLiquidCapture.FrameUpdated += f => ApplyLiquidFrame(ResultsGlassPanel, f);
        _resultsLiquidCapture.CaptureFailed += _ => ResultsGlassPanel.DisableLiquidGlass();

        Closed += (_, _) =>
        {
            _searchLiquidCapture.Dispose();
            _resultsLiquidCapture.Dispose();
        };

        Deactivated += (_, _) => HideLauncher();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HideLauncher();
            }
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
                exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
                NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
            }
        }
        catch
        {
            // Ignore.
        }
    }

    public void ToggleOpen()
    {
        if (IsVisible)
        {
            HideLauncher();
            return;
        }

        // Position centered in upper-middle third (Spotlight style)
        var work = SystemParameters.WorkArea;
        Left = work.Left + ((work.Width - Width) / 2.0);
        Top = work.Top + Math.Max(80, work.Height * 0.22);

        SearchBox.Text = string.Empty;
        _results.Clear();
        ResultsGlassPanel.Visibility = Visibility.Collapsed;

        Show();
        Activate();
        SearchBox.Focus();

        StartLauncherLiquidGlass();

        // Build/refresh lightweight index asynchronously on first open
        if (_cachedIndex is null)
        {
            _ = BuildIndexAsync();
        }
    }

    public void HideLauncher()
    {
        _searchCts?.Cancel();
        _searchLiquidCapture.Stop();
        _resultsLiquidCapture.Stop();
        if (IsVisible) Hide();
    }

    private void StartLauncherLiquidGlass()
    {
        if (GlassWindowHelper.GetAutomaticFallbackReason(_config.Appearance) is not null)
        {
            SearchGlassPanel.DisableLiquidGlass();
            ResultsGlassPanel.DisableLiquidGlass();
            return;
        }

        bool isDark = ThemeService.BuildPalette(_config.Appearance).IsDarkMode;
        if (SearchGlassPanel.EnableLiquidGlass(_config.Appearance, isDark))
        {
            _searchLiquidCapture.TryStart();
        }
    }

    private void SyncResultsLiquidGlass()
    {
        if (ResultsGlassPanel.Visibility != Visibility.Visible || GlassWindowHelper.GetAutomaticFallbackReason(_config.Appearance) is not null)
        {
            _resultsLiquidCapture.Stop();
            ResultsGlassPanel.DisableLiquidGlass();
            return;
        }

        bool isDark = ThemeService.BuildPalette(_config.Appearance).IsDarkMode;
        if (ResultsGlassPanel.EnableLiquidGlass(_config.Appearance, isDark))
        {
            if (_resultsLiquidCapture.IsRunning) _resultsLiquidCapture.ForceRecaptureOnce();
            else _resultsLiquidCapture.TryStart();
        }
    }

    private void ApplyLiquidFrame(Controls.GlassPanel panel, LiquidBackdropFrame frame)
    {
        if (!IsVisible) return;
        bool isDark = ThemeService.BuildPalette(_config.Appearance).IsDarkMode;
        panel.UpdateLiquidBackdrop(frame, _config.Appearance, isDark);
    }

    private NativeMethods.RECT? GetPanelRectPx(Controls.GlassPanel panel)
    {
        if (!IsLoaded || !IsVisible || panel.Visibility != Visibility.Visible || panel.ActualWidth <= 0 || panel.ActualHeight <= 0)
            return null;

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Point pt = panel.PointToScreen(new Point(0, 0));
            int w = (int)Math.Round(panel.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Round(panel.ActualHeight * dpi.DpiScaleY);
            if (w <= 0 || h <= 0) return null;
            return new NativeMethods.RECT
            {
                Left = (int)Math.Round(pt.X),
                Top = (int)Math.Round(pt.Y),
                Right = (int)Math.Round(pt.X) + w,
                Bottom = (int)Math.Round(pt.Y) + h
            };
        }
        catch
        {
            return null;
        }
    }

    private Task BuildIndexAsync()
    {
        return Task.Run(() =>
        {
            var items = new List<(string Name, string Path, string Category)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Pinned apps
            foreach (var app in _config.PinnedApps)
            {
                if (!string.IsNullOrWhiteSpace(app.TargetPath) && seen.Add(app.Name))
                {
                    items.Add((app.Name, app.TargetPath, "Pinned App"));
                }
            }

            // 2. Start Menu shortcuts (.lnk)
            string[] startDirs =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            ];

            foreach (string dir in startDirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (!string.IsNullOrWhiteSpace(name)
                            && !name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)
                            && seen.Add("app:" + name))
                        {
                            items.Add((name, file, "App"));
                        }
                    }
                }
                catch
                {
                    // Skip restricted subdirectories.
                }
            }

            // 3. Top-level user files in Desktop, Documents, Downloads
            string[] fileDirs =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                NativeMethods.DownloadsPath
            ];

            foreach (string dir in fileDirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (string entry in Directory.EnumerateFileSystemEntries(dir).Take(120))
                    {
                        string name = Path.GetFileName(entry);
                        if (!string.IsNullOrWhiteSpace(name) && seen.Add("file:" + entry))
                        {
                            items.Add((name, entry, Directory.Exists(entry) ? "Folder" : "File"));
                        }
                    }
                }
                catch
                {
                    // Skip restricted folders.
                }
            }

            _cachedIndex = items;
        });
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        string query = SearchBox.Text.Trim();
        PlaceholderText.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        if (string.IsNullOrEmpty(query))
        {
            _results.Clear();
            ResultsGlassPanel.Visibility = Visibility.Collapsed;
            return;
        }

        _ = RunSearchAsync(query, cts.Token);
    }

    private async Task RunSearchAsync(string query, CancellationToken token)
    {
        try
        {
            if (_cachedIndex is null)
            {
                await BuildIndexAsync().ConfigureAwait(false);
            }

            if (token.IsCancellationRequested) return;

            var matches = new List<LauncherResultItem>();

            // 1. Instant Math Expression Evaluator
            if (SimpleMathEvaluator.TryEvaluate(query, out double mathVal))
            {
                string formatted = mathVal.ToString("G12", CultureInfo.InvariantCulture);
                matches.Add(new LauncherResultItem
                {
                    Title = $"= {formatted}",
                    Subtitle = $"Press Enter to copy result of {query}",
                    Category = "Calculator",
                    MathResult = formatted
                });
            }

            // 2. Match indexed apps & files (prioritizing prefix matches)
            var index = _cachedIndex ?? [];
            var filtered = index
                .Where(x => x.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(x => x.Category == "File" ? 1 : 0)
                .ThenBy(x => x.Name.Length)
                .Take(8)
                .ToList();

            foreach (var item in filtered)
            {
                var icon = await _iconCache.GetIconAsync(item.Path, item.Name, 64).ConfigureAwait(false);
                matches.Add(new LauncherResultItem
                {
                    Title = item.Name,
                    Subtitle = item.Path,
                    Category = item.Category,
                    Path = item.Path,
                    Icon = icon
                });
            }

            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                _results.Clear();
                foreach (var m in matches) _results.Add(m);

                ResultsGlassPanel.Visibility = _results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_results.Count > 0) ResultsList.SelectedIndex = 0;
                Dispatcher.BeginInvoke(SyncResultsLiquidGlass, System.Windows.Threading.DispatcherPriority.Loaded);
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystroke.
        }
        catch (Exception ex)
        {
            Logger.Warn($"Quick Launcher search error: {ex.Message}");
        }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (_results.Count == 0) return;

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            ResultsList.SelectedIndex = (ResultsList.SelectedIndex + 1) % _results.Count;
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
        }
        else if (e.Key == Key.Up)
        {
            e.Handled = true;
            ResultsList.SelectedIndex = ResultsList.SelectedIndex <= 0 ? _results.Count - 1 : ResultsList.SelectedIndex - 1;
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ExecuteSelected();
        }
    }

    private void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(ResultsList, source) is ListBoxItem row)
        {
            row.IsSelected = true;
            e.Handled = true;
            ExecuteSelected();
        }
    }

    private void ExecuteSelected()
    {
        if (ResultsList.SelectedItem is not LauncherResultItem item) return;

        try
        {
            if (item.MathResult is not null)
            {
                System.Windows.Clipboard.SetText(item.MathResult);
                HideLauncher();
                return;
            }

            if (!string.IsNullOrWhiteSpace(item.Path))
            {
                if (item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = item.Path, UseShellExecute = true });
                }
                else
                {
                    Process.Start(new ProcessStartInfo { FileName = item.Path, UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Quick Launcher failed executing '{item.Title}'.", ex);
        }
        finally
        {
            HideLauncher();
        }
    }
}

/// <summary>
/// Safe recursive-descent math evaluator supporting +, -, *, /, %, ^, and parentheses.
/// </summary>
internal static class SimpleMathEvaluator
{
    public static bool TryEvaluate(string input, out double result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(input) || input.Length > 256) return false;

        // Require at least one operator so plain numbers don't clutter app search
        bool hasOp = false;
        foreach (char c in input)
        {
            if (c is '+' or '-' or '*' or '/' or '%' or '^') hasOp = true;
            else if (!char.IsDigit(c) && c is not ('.' or ' ' or '(' or ')')) return false;
        }
        if (!hasOp) return false;

        try
        {
            int pos = 0;
            double val = ParseExpression(input, ref pos);
            SkipSpaces(input, ref pos);
            if (pos != input.Length || double.IsNaN(val) || double.IsInfinity(val)) return false;
            result = val;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static double ParseExpression(string s, ref int pos)
    {
        double left = ParseTerm(s, ref pos);
        while (true)
        {
            SkipSpaces(s, ref pos);
            if (pos < s.Length && s[pos] == '+') { pos++; left += ParseTerm(s, ref pos); }
            else if (pos < s.Length && s[pos] == '-') { pos++; left -= ParseTerm(s, ref pos); }
            else break;
        }
        return left;
    }

    private static double ParseTerm(string s, ref int pos)
    {
        double left = ParsePower(s, ref pos);
        while (true)
        {
            SkipSpaces(s, ref pos);
            if (pos < s.Length && s[pos] == '*') { pos++; left *= ParsePower(s, ref pos); }
            else if (pos < s.Length && s[pos] == '/') { pos++; left /= ParsePower(s, ref pos); }
            else if (pos < s.Length && s[pos] == '%') { pos++; left %= ParsePower(s, ref pos); }
            else break;
        }
        return left;
    }

    private static double ParsePower(string s, ref int pos)
    {
        SkipSpaces(s, ref pos);
        if (pos < s.Length && s[pos] == '+') { pos++; return ParsePower(s, ref pos); }
        if (pos < s.Length && s[pos] == '-') { pos++; return -ParsePower(s, ref pos); }
        double b = ParseFactor(s, ref pos);
        SkipSpaces(s, ref pos);
        if (pos < s.Length && s[pos] == '^')
        {
            pos++;
            return Math.Pow(b, ParsePower(s, ref pos));
        }
        return b;
    }

    private static double ParseFactor(string s, ref int pos)
    {
        SkipSpaces(s, ref pos);

        if (pos < s.Length && s[pos] == '(')
        {
            pos++;
            double inner = ParseExpression(s, ref pos);
            SkipSpaces(s, ref pos);
            if (pos >= s.Length || s[pos] != ')') throw new FormatException();
            pos++;
            return inner;
        }

        int start = pos;
        while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.')) pos++;
        if (pos == start) throw new FormatException();
        return double.Parse(s[start..pos], CultureInfo.InvariantCulture);
    }

    private static void SkipSpaces(string s, ref int pos)
    {
        while (pos < s.Length && s[pos] == ' ') pos++;
    }
}
