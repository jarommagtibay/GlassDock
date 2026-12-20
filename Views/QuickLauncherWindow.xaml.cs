using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
    public string? WebSearchUrl { get; init; }
    public string? Glyph { get; init; }
    public ImageSource? Icon { get; set; }
}

/// <summary>
/// Step 3 Glass Search Popup (640px wide, 20px radius, Step 1 neutral glass):
/// - Centered above the dock, 56px search field with Fluent glyph, auto-focus, Esc closes.
/// - Empty state: Top apps (4x2 grid of 8 icons) + Recent (up to 6 items). Zero news/ads/web content.
/// - Typed grouped results (&lt;100ms cached index): Calculator, Apps, Settings (ms-settings:),
///   Files, and final "Search the web" row + quiet "Open in Windows Search" footer.
/// - Arrow keys, Enter to open, Ctrl+Enter to run as administrator, 150ms fade + scale (0.97 -> 1).
/// </summary>
public partial class QuickLauncherWindow : Window
{
    private static readonly (string Name, string Target, string Keywords)[] BuiltInSettings =
    [
        ("Windows Settings", "ms-settings:", "settings system"),
        ("Wi-Fi Settings", "ms-settings:network-wifi", "wifi wireless internet network"),
        ("Bluetooth & Devices", "ms-settings:bluetooth", "bluetooth headphones mouse keyboard"),
        ("Display Settings", "ms-settings:display", "screen resolution scale monitor brightness"),
        ("Sound Settings", "ms-settings:sound", "audio volume microphone speaker"),
        ("Power & Battery", "ms-settings:powersleep", "battery sleep power"),
        ("Installed Apps", "ms-settings:appsfeatures", "uninstall programs software"),
        ("Windows Update", "ms-settings:windowsupdate", "update security patch"),
        ("Personalization", "ms-settings:personalization", "wallpaper theme dark light colors"),
        ("Privacy & Security", "ms-settings:privacy", "permissions camera mic defender"),
        ("Task Manager", "taskmgr.exe", "processes performance cpu memory"),
        ("Control Panel", "control.exe", "legacy settings devices")
    ];

    private readonly DockConfig _config;
    private readonly IconCacheService _iconCache;
    private readonly ObservableCollection<LauncherResultItem> _results = [];
    private readonly DesktopBackdropCaptureService _searchLiquidCapture;
    private readonly List<LauncherResultItem> _recentItems = [];

    private List<(string Name, string Path, string Category)>? _cachedIndex;
    private CancellationTokenSource? _searchCts;
    private bool _isHiding;

    public event Action<bool>? OpenStateChanged;

    public QuickLauncherWindow(DockConfig config, IconCacheService iconCache)
    {
        _config = config;
        _iconCache = iconCache;

        InitializeComponent();
        ResultsList.ItemsSource = _results;

        _searchLiquidCapture = new DesktopBackdropCaptureService(this, () => GetPanelRectPx(SearchGlassPanel), freezeOnOpenMode: true);
        _searchLiquidCapture.FrameUpdated += ApplyLiquidFrame;
        _searchLiquidCapture.CaptureFailed += _ => SearchGlassPanel.DisableLiquidGlass();

        Closed += (_, _) => _searchLiquidCapture.Dispose();
        Deactivated += (_, _) => HideLauncher();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HideLauncher();
            }
        };

        // Pre-warm background index asynchronously so first search is < 100ms
        _ = BuildIndexAsync();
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
        catch { }
    }

    public void ToggleOpen(FrameworkElement? dockPillAnchor = null)
    {
        if (IsVisible && !_isHiding)
        {
            HideLauncher();
            return;
        }

        _isHiding = false;
        SearchBox.Text = string.Empty;
        _results.Clear();
        ResultsList.Visibility = Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Visible;
        PopulateEmptyState();

        PositionCenteredAboveDock(dockPillAnchor);

        Show();
        Activate();
        SearchBox.Focus();
        OpenStateChanged?.Invoke(true);

        PlayOpenAnimation();
        Dispatcher.BeginInvoke(StartLauncherLiquidGlass, System.Windows.Threading.DispatcherPriority.Loaded);

        if (_cachedIndex is null) _ = BuildIndexAsync();
    }

    private void PositionCenteredAboveDock(FrameworkElement? dockPillAnchor)
    {
        var work = SystemParameters.WorkArea;
        double desiredLeft = work.Left + ((work.Width - Width) / 2.0);
        double desiredTop = work.Top + Math.Max(72, work.Height * 0.20);

        if (dockPillAnchor is not null && dockPillAnchor.IsLoaded)
        {
            try
            {
                var dpi = VisualTreeHelper.GetDpi(dockPillAnchor);
                double dx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                double dy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                Point pt = dockPillAnchor.PointToScreen(new Point(0, 0));
                double pillCenterX = (pt.X / dx) + (dockPillAnchor.ActualWidth / 2.0);
                double pillTopY = pt.Y / dy;

                desiredLeft = Math.Clamp(pillCenterX - (Width / 2.0), work.Left - 24, work.Right - Width + 24);
                double estHeight = ActualHeight > 120 ? ActualHeight : 440;
                desiredTop = Math.Clamp(pillTopY - estHeight - 8.0, work.Top + 12.0, work.Bottom - estHeight);
            }
            catch { }
        }

        Left = desiredLeft;
        Top = desiredTop;
    }

    private void PlayOpenAnimation()
    {
        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            PopupMotionRoot.Opacity = 1.0;
            PopupScale.ScaleX = 1.0;
            PopupScale.ScaleY = 1.0;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PopupMotionRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
        PopupScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1.0, dur) { EasingFunction = ease });
        PopupScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1.0, dur) { EasingFunction = ease });
    }

    public void HideLauncher()
    {
        if (!IsVisible || _isHiding) return;
        _isHiding = true;
        _searchCts?.Cancel();
        _searchLiquidCapture.Stop();
        OpenStateChanged?.Invoke(false);

        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            Hide();
            _isHiding = false;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(1.0, 0.0, dur) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_isHiding)
            {
                Hide();
                _isHiding = false;
            }
        };
        PopupMotionRoot.BeginAnimation(OpacityProperty, fade);
        PopupScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 0.97, dur) { EasingFunction = ease });
        PopupScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.97, dur) { EasingFunction = ease });
    }

    private void PopulateEmptyState()
    {
        TopAppsGrid.Children.Clear();
        RecentListPanel.Children.Clear();

        // Top apps: up to 8 apps (pinned first, then cached Start Menu apps)
        var topCandidates = new List<(string Name, string Path)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pin in _config.PinnedApps)
        {
            if (!string.IsNullOrWhiteSpace(pin.TargetPath) && seen.Add(pin.Name))
                topCandidates.Add((pin.Name, pin.TargetPath));
        }

        if (_cachedIndex is not null)
        {
            foreach (var item in _cachedIndex)
            {
                if (topCandidates.Count >= 8) break;
                if (item.Category is "App" or "Pinned App" && seen.Add(item.Name))
                    topCandidates.Add((item.Name, item.Path));
            }
        }

        foreach (var app in topCandidates.Take(8))
        {
            var captured = app;
            var img = new Image { Width = 28, Height = 28, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 5) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var lbl = new TextBlock
            {
                Text = captured.Name,
                FontSize = 11.5,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var tileStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            tileStack.Children.Add(img);
            tileStack.Children.Add(lbl);

            var btn = new Button
            {
                Content = tileStack,
                Padding = new Thickness(6, 8, 6, 8),
                Margin = new Thickness(3)
            };
            btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassListRowButtonStyle");
            btn.Click += (_, _) => LaunchEntry(new LauncherResultItem
            {
                Title = captured.Name,
                Subtitle = captured.Path,
                Category = "Apps",
                Path = captured.Path
            }, runAsAdmin: (Keyboard.Modifiers & ModifierKeys.Control) != 0);

            TopAppsGrid.Children.Add(btn);
            _ = LoadIconAsync(captured.Path, captured.Name, img);
        }

        // Recent: up to 6 recently opened items (fallback to recent Downloads if empty)
        var recents = _recentItems.Take(6).ToList();
        if (recents.Count == 0 && _cachedIndex is not null)
        {
            recents = _cachedIndex
                .Where(x => x.Category is "File" or "Folder")
                .Take(6)
                .Select(x => new LauncherResultItem { Title = x.Name, Subtitle = x.Path, Category = x.Category, Path = x.Path })
                .ToList();
        }

        RecentHeader.Visibility = recents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var rec in recents)
        {
            var captured = rec;
            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var img = new Image { Width = 20, Height = 20, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var titleTb = new TextBlock { Text = captured.Title, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var catTb = new TextBlock { Text = captured.Category, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            catTb.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

            Grid.SetColumn(img, 0);
            Grid.SetColumn(titleTb, 1);
            Grid.SetColumn(catTb, 2);
            rowGrid.Children.Add(img);
            rowGrid.Children.Add(titleTb);
            rowGrid.Children.Add(catTb);

            var btn = new Button { Content = rowGrid, MinHeight = 36, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 3) };
            btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassListRowButtonStyle");
            btn.Click += (_, _) => LaunchEntry(captured, runAsAdmin: (Keyboard.Modifiers & ModifierKeys.Control) != 0);
            RecentListPanel.Children.Add(btn);

            if (!string.IsNullOrWhiteSpace(captured.Path))
                _ = LoadIconAsync(captured.Path, captured.Title, img);
        }
    }

    private async Task LoadIconAsync(string path, string name, Image target)
    {
        try
        {
            var icon = await _iconCache.GetIconAsync(path, name, 48).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => target.Source = icon);
        }
        catch { }
    }

    private void StartLauncherLiquidGlass()
    {
        if (GlassWindowHelper.GetAutomaticFallbackReason(_config.Appearance) is not null)
        {
            SearchGlassPanel.DisableLiquidGlass();
            return;
        }

        bool isDark = ThemeService.BuildPalette(_config.Appearance).IsDarkMode;
        if (SearchGlassPanel.EnableLiquidGlass(_config.Appearance, isDark))
        {
            if (_searchLiquidCapture.IsRunning) _searchLiquidCapture.ForceRecaptureOnce();
            else _searchLiquidCapture.TryStart();
        }
    }

    private void ApplyLiquidFrame(LiquidBackdropFrame frame)
    {
        if (!IsVisible) return;
        bool isDark = ThemeService.BuildPalette(_config.Appearance).IsDarkMode;
        SearchGlassPanel.UpdateLiquidBackdrop(frame, _config.Appearance, isDark);
    }

    private NativeMethods.RECT? GetPanelRectPx(Controls.GlassPanel panel)
    {
        if (!IsLoaded || !IsVisible || panel.ActualWidth <= 0 || panel.ActualHeight <= 0)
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
        catch { return null; }
    }

    private Task BuildIndexAsync()
    {
        return Task.Run(() =>
        {
            var items = new List<(string Name, string Path, string Category)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var app in _config.PinnedApps)
            {
                if (!string.IsNullOrWhiteSpace(app.TargetPath) && seen.Add("app:" + app.Name))
                    items.Add((app.Name, app.TargetPath, "Apps"));
            }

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
                            items.Add((name, file, "Apps"));
                        }
                    }
                }
                catch { }
            }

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
                            items.Add((name, entry, "Files"));
                    }
                }
                catch { }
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
            ResultsList.Visibility = Visibility.Collapsed;
            EmptyStatePanel.Visibility = Visibility.Visible;
            return;
        }

        EmptyStatePanel.Visibility = Visibility.Collapsed;
        _ = RunSearchAsync(query, cts.Token);
    }

    private async Task RunSearchAsync(string query, CancellationToken token)
    {
        try
        {
            if (_cachedIndex is null)
                await BuildIndexAsync().ConfigureAwait(false);
            if (token.IsCancellationRequested) return;

            var matches = new List<LauncherResultItem>();

            // 1. Calculator (instant math)
            if (SimpleMathEvaluator.TryEvaluate(query, out double mathVal))
            {
                string formatted = mathVal.ToString("G12", CultureInfo.InvariantCulture);
                matches.Add(new LauncherResultItem
                {
                    Title = $"= {formatted}",
                    Subtitle = $"Press Enter to copy result of {query}",
                    Category = "Calculator",
                    MathResult = formatted,
                    Glyph = "\uE8EF"
                });
            }

            // 2. Apps (fast cached index -> < 100ms)
            var index = _cachedIndex ?? [];
            var appHits = index
                .Where(x => x.Category == "Apps" && x.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(x => x.Name.Length)
                .Take(5)
                .ToList();

            foreach (var app in appHits)
            {
                var icon = await _iconCache.GetIconAsync(app.Path, app.Name, 48).ConfigureAwait(false);
                matches.Add(new LauncherResultItem { Title = app.Name, Subtitle = app.Path, Category = "Apps", Path = app.Path, Icon = icon });
            }

            // 3. Settings (ms-settings: pages)
            var settingHits = BuiltInSettings
                .Where(s => s.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                         || s.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(3);
            foreach (var s in settingHits)
            {
                matches.Add(new LauncherResultItem
                {
                    Title = s.Name,
                    Subtitle = s.Target,
                    Category = "Settings",
                    Path = s.Target,
                    Glyph = "\uE713"
                });
            }

            // 4. Files
            var fileHits = index
                .Where(x => x.Category == "Files" && x.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(x => x.Name.Length)
                .Take(4)
                .ToList();

            foreach (var file in fileHits)
            {
                var icon = await _iconCache.GetIconAsync(file.Path, file.Name, 48).ConfigureAwait(false);
                matches.Add(new LauncherResultItem { Title = file.Name, Subtitle = file.Path, Category = "Files", Path = file.Path, Icon = icon });
            }

            // 5. Final row: Search the web (opens default browser)
            matches.Add(new LauncherResultItem
            {
                Title = $"Search the web for \"{query}\"",
                Subtitle = "Opens in your default browser",
                Category = "Web",
                WebSearchUrl = "https://www.google.com/search?q=" + Uri.EscapeDataString(query),
                Glyph = "\uE774"
            });

            if (token.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                _results.Clear();
                foreach (var m in matches) _results.Add(m);
                ResultsList.Visibility = Visibility.Visible;
                if (_results.Count > 0) ResultsList.SelectedIndex = 0;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn($"Glass Search error: {ex.Message}");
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
            bool runAsAdmin = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ResultsList.SelectedItem is LauncherResultItem selected)
            {
                LaunchEntry(selected, runAsAdmin);
            }
        }
    }

    private void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(ResultsList, source) is ListBoxItem row)
        {
            row.IsSelected = true;
            e.Handled = true;
            if (ResultsList.SelectedItem is LauncherResultItem selected)
            {
                LaunchEntry(selected, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
            }
        }
    }

    private void OnOpenWindowsSearchClick(object sender, RoutedEventArgs e)
    {
        HideLauncher();
        TaskbarHelper.OpenWindowsSearch();
    }

    private void LaunchEntry(LauncherResultItem item, bool runAsAdmin)
    {
        try
        {
            if (item.MathResult is not null)
            {
                System.Windows.Clipboard.SetText(item.MathResult);
                SettingsService.ShowQuietToast($"Copied {item.MathResult}");
                HideLauncher();
                return;
            }

            if (!string.IsNullOrWhiteSpace(item.WebSearchUrl))
            {
                Process.Start(new ProcessStartInfo { FileName = item.WebSearchUrl, UseShellExecute = true });
                HideLauncher();
                return;
            }

            if (!string.IsNullOrWhiteSpace(item.Path))
            {
                ProcessStartInfo psi = item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                    ? new ProcessStartInfo { FileName = "explorer.exe", Arguments = item.Path, UseShellExecute = true }
                    : new ProcessStartInfo { FileName = item.Path, UseShellExecute = true };

                if (runAsAdmin && !item.Path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
                    && !item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    psi.Verb = "runas";
                }

                Process.Start(psi);

                // Track in Recent list (top 6)
                _recentItems.RemoveAll(r => string.Equals(r.Path, item.Path, StringComparison.OrdinalIgnoreCase));
                _recentItems.Insert(0, item);
                if (_recentItems.Count > 6) _recentItems.RemoveRange(6, _recentItems.Count - 6);
            }
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            SettingsService.ShowQuietToast("Cancelled");
        }
        catch (Exception ex)
        {
            Logger.Error($"Glass Search failed executing '{item.Title}'.", ex);
            SettingsService.ShowQuietToast($"Could not open {item.Title}");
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
