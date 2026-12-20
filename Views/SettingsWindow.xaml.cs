using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Services;

namespace GlassDock.Views;

internal readonly record struct SettingsSearchEntry(string Label, string PageKey, string MatchText, string Keywords);

/// <summary>
/// Standalone Liquid Glass Settings window with minimize/close controls, smooth frameless resizing,
/// saved window bounds &amp; last page (validated against connected monitors), cross-page sidebar search,
/// lazy-loaded tabs (Items, Look, Dock, Widgets, About), Undo toast, sliding Add sheet,
/// Item Edit popup, and drag-and-drop onto Settings.
/// </summary>
public partial class SettingsWindow : Window
{
    internal static readonly SettingsSearchEntry[] SearchCatalog =
    [
        // Items
        new("Dock items", "Items", "Dock items", "apps pinned shortcuts reorder"),
        new("Add item", "Items", "Add item", "pin app folder website shortcut store uwp"),
        // Look
        new("Presets", "Look", "Presets", "crystal midnight sky aurora graphite style"),
        new("Theme", "Look", "Theme", "auto light dark appearance mode"),
        new("Accent color", "Look", "Accent color", "hue hex swatch match windows color"),
        new("Match Windows accent", "Look", "Match Windows accent", "color theme system"),
        new("Glass tint", "Look", "Glass tint", "neutral colorless accent custom glassmorphism"),
        new("Transparency", "Look", "Transparency", "opacity clear glass tint"),
        new("Frost", "Look", "Frost", "blur gpu gaussian glassmorphism"),
        new("Refraction", "Look", "Refraction", "liquid glass bend lens bevel shader"),
        new("Edge thickness", "Look", "Edge thickness", "liquid glass rim bevel width"),
        new("Highlight", "Look", "Highlight", "liquid glass specular rim glow fresnel"),
        new("Corner roundness", "Look", "Corner roundness", "radius pill rounded corners"),
        new("Wallpaper adaptive tint", "Look", "Wallpaper adaptive tint", "background color blend"),
        new("Show GlassDock in screenshots and recordings", "Look", "Show GlassDock in screenshots", "capture screen recording fallback wda"),
        // Dock
        new("Auto-fit icon size", "Dock", "Auto-fit icon size", "match taskbar height fit icons"),
        new("Icon size", "Dock", "Icon size", "scale pixels dock size"),
        new("Magnification", "Dock", "Magnification", "hover zoom macos bounce"),
        new("Icon spacing", "Dock", "Icon spacing", "gap padding"),
        new("Position", "Dock", "Position", "bottom left right edge"),
        new("Screen edge margin", "Dock", "Screen edge margin", "gap offset bottom"),
        new("Reserve screen space", "Dock", "Reserve screen space", "appbar maximize work area"),
        new("Reserved space", "Dock", "Reserved space", "match windows taskbar fit dock custom dips"),
        new("Auto-hide dock", "Dock", "Auto-hide dock", "hide overlap slide"),
        new("Auto-hide delay", "Dock", "Auto-hide delay", "timer seconds hover"),
        new("Hide Windows taskbar", "Dock", "Hide Windows taskbar", "replace taskbar shell"),
        new("Show running-app dots", "Dock", "Show running-app dots", "indicator active"),
        new("Show labels on hover", "Dock", "Show labels on hover", "tooltips names"),
        new("Uniform icon plates", "Dock", "Uniform icon plates", "rounded square background"),
        new("Show all running apps", "Dock", "Show all running apps", "unpinned open windows"),
        new("Show on all monitors", "Dock", "Show on all monitors", "multi-monitor displays"),
        new("Start with Windows", "Dock", "Start with Windows", "startup boot autostart launch"),
        new("Show Search", "Dock", "Show Search", "taskbar search icon quick launcher"),
        new("Task View button", "Dock", "Task View button", "taskbar virtual desktops win+tab"),
        new("Notification Center button", "Dock", "Notification Center button", "taskbar action center win+n"),
        new("System Tray popup", "Dock", "System Tray popup", "tray icons notification chevron beta"),
        new("Open Settings hotkey", "Dock", "Open Settings hotkey", "shortcut keyboard ctrl+alt+d"),
        new("Performance mode", "Dock", "Performance mode", "cpu gpu battery saver auto smooth fps suspend fullscreen"),
        new("Run GlassDock as administrator", "Dock", "Run GlassDock as administrator", "elevated uac task manager scheduled task"),
        new("Experimental: window genie effect", "Dock", "Experimental: window genie effect", "animation minimize restore mesh 3d squeeze"),
        // Widgets
        new("Clock & Calendar", "Widgets", "Clock", "time date 24-hour calendar"),
        new("Spotify & Media", "Widgets", "Media", "music player spotify album art"),
        new("Quick Settings", "Widgets", "Quick Settings", "volume brightness wifi bluetooth battery"),
        new("Weather", "Widgets", "Weather", "forecast temperature celsius fahrenheit location"),
        new("Sticky Notes", "Widgets", "Sticky Notes", "notes memo pastel"),
        new("Clipboard History", "Widgets", "Clipboard History", "copy paste snippets"),
        new("Pomodoro Timer", "Widgets", "Pomodoro", "focus break timer minutes"),
        new("System Monitor", "Widgets", "System Monitor", "cpu ram network graph"),
        // Tray
        new("System Tray chevron & flyout", "Tray", "Show System Tray", "tray icons hidden overflow notification chevron bar flyout hide"),
        // About
        new("Open Config Folder", "About", "Open Config Folder", "appdata json file"),
        new("Diagnostics", "About", "Diagnostics", "debug windows filter fallback glass report"),
        new("Export settings", "About", "Export settings", "backup json save"),
        new("Import settings", "About", "Import settings", "restore json load"),
        new("Restore Windows taskbar", "About", "Restore Windows taskbar", "unhide recovery shell"),
        new("Quit GlassDock", "About", "Quit GlassDock", "exit close shutdown"),
        new("Reset to default", "About", "Reset to default", "factory clear wipe")
    ];

    private readonly SettingsService _settingsService;
    private readonly IconCacheService _iconCache;
    private readonly IReadOnlyList<WidgetDescriptor> _availableWidgets;
    private readonly Action<string> _onChanged;
    private readonly Dictionary<string, UIElement> _lazyPages = new(StringComparer.OrdinalIgnoreCase);

    private readonly DispatcherTimer _undoTimer;
    private readonly DesktopBackdropCaptureService _shellLiquidCapture;
    private Action? _pendingUndoAction;
    private bool _boundsInitialized;
    private bool _suppressBoundsSave;

    public SettingsService SettingsService => _settingsService;
    public IconCacheService IconCache => _iconCache;
    public IReadOnlyList<WidgetDescriptor> AvailableWidgets => _availableWidgets;
    public bool ShowWelcomeBanner { get; set; }

    public SettingsWindow(
        SettingsService settingsService,
        IconCacheService iconCache,
        IReadOnlyList<WidgetDescriptor> availableWidgets,
        Action<string> onChanged,
        bool showWelcomeBanner = false)
    {
        _settingsService = settingsService;
        _iconCache = iconCache;
        _availableWidgets = availableWidgets;
        _onChanged = onChanged;
        ShowWelcomeBanner = showWelcomeBanner;

        InitializeComponent();
        ApplySavedWindowBounds();

        HotkeyHintText.Text = _settingsService.Current.Behavior.SettingsHotkey;

        _undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _undoTimer.Tick += (_, _) => HideUndoToast();

        _shellLiquidCapture = new DesktopBackdropCaptureService(this, GetShellScreenRectPx, freezeOnOpenMode: true);
        _shellLiquidCapture.FrameUpdated += OnShellLiquidFrameUpdated;
        _shellLiquidCapture.CaptureFailed += _ => ShellGlassPanel.DisableLiquidGlass();

        Loaded += (_, _) =>
        {
            string startPage = ShowWelcomeBanner
                ? "Items"
                : _settingsService.Current.SettingsWindow.LastPage;
            SelectTab(startPage);
            _boundsInitialized = true;
            SyncShellLiquidGlass();
        };
        LocationChanged += (_, _) =>
        {
            _shellLiquidCapture.ForceRecaptureOnce();
            PersistCurrentWindowBounds(saveNow: false);
        };
        SizeChanged += (_, _) =>
        {
            if (IsLoaded) _shellLiquidCapture.ForceRecaptureOnce();
            PersistCurrentWindowBounds(saveNow: false);
        };
        Closed += (_, _) =>
        {
            PersistCurrentWindowBounds(saveNow: true);
            _undoTimer.Stop();
            _shellLiquidCapture.Dispose();
        };
        PreviewKeyDown += OnSettingsKeyDown;
    }

    internal static List<SettingsSearchEntry> SearchSettings(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        string q = query.Trim();

        return SearchCatalog
            .Where(e => e.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || e.PageKey.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || e.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Label.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(e => e.Label.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(12)
            .ToList();
    }

    private void ApplySavedWindowBounds()
    {
        _suppressBoundsSave = true;
        try
        {
            var saved = _settingsService.Current.SettingsWindow;
            var monitors = MonitorHelper.GetAllMonitors().Select(m => m.WorkAreaPx).ToList();
            var dpi = VisualTreeHelper.GetDpi(this);
            var (useSaved, left, top, width, height) = SettingsService.ValidateSettingsWindowBounds(
                saved, monitors, dpi.DpiScaleX, dpi.DpiScaleY);

            Width = width;
            Height = height;

            if (useSaved)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }
        finally
        {
            _suppressBoundsSave = false;
        }
    }

    private void PersistCurrentWindowBounds(bool saveNow)
    {
        if (!_boundsInitialized || _suppressBoundsSave || WindowState != WindowState.Normal) return;
        if (double.IsNaN(Left) || double.IsNaN(Top) || Width < MinWidth || Height < MinHeight) return;

        var sw = _settingsService.Current.SettingsWindow;
        sw.Left = Math.Round(Left);
        sw.Top = Math.Round(Top);
        sw.Width = Math.Round(Width);
        sw.Height = Math.Round(Height);

        if (saveNow) _ = _settingsService.SaveImmediateAsync();
        else _settingsService.ScheduleDebouncedSave();
    }

    public void NotifyDockLive(string category, bool saveNow = false)
    {
        _settingsService.NotifySettingChanged(category, saveNow);
        RefreshLive(category);
    }

    public void RefreshLive(string category)
    {
        HotkeyHintText.Text = _settingsService.Current.Behavior.SettingsHotkey;
        _onChanged(category);
        if (category is "Look" or "All")
        {
            SyncShellLiquidGlass();
        }
    }

    private void SyncShellLiquidGlass()
    {
        var app = _settingsService.Current.Appearance;
        string? fallbackReason = GlassWindowHelper.GetAutomaticFallbackReason(app);

        if (fallbackReason is null)
        {
            var palette = ThemeService.BuildPalette(app);
            if (ShellGlassPanel.IsLiquidGlassActive && _shellLiquidCapture.IsRunning)
            {
                ShellGlassPanel.UpdateLiquidParams(app, palette.IsDarkMode);
                ShellGlassPanel.TintOverrideBrush = null;
                return;
            }

            bool ok = ShellGlassPanel.EnableLiquidGlass(app, palette.IsDarkMode);
            if (ok && _shellLiquidCapture.TryStart())
            {
                ShellGlassPanel.TintOverrideBrush = null;
                return;
            }
        }

        _shellLiquidCapture.Stop();
        ShellGlassPanel.DisableLiquidGlass();
        var fallbackPalette = ThemeService.BuildPalette(app, forceQuality: GlassQuality.Low);
        ShellGlassPanel.TintOverrideBrush = fallbackPalette.GlassTintBrush;
    }

    private NativeMethods.RECT? GetShellScreenRectPx()
    {
        if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized || ShellGlassPanel.ActualWidth <= 0 || ShellGlassPanel.ActualHeight <= 0)
        {
            return null;
        }

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Point pt = ShellGlassPanel.PointToScreen(new Point(0, 0));
            int w = (int)Math.Round(ShellGlassPanel.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Round(ShellGlassPanel.ActualHeight * dpi.DpiScaleY);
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

    private void OnShellLiquidFrameUpdated(LiquidBackdropFrame frame)
    {
        if (!IsVisible) return;
        var app = _settingsService.Current.Appearance;
        var palette = ThemeService.BuildPalette(app);
        ShellGlassPanel.UpdateLiquidBackdrop(frame, app, palette.IsDarkMode);
    }

    private void OnSidebarMouseMove(object sender, MouseEventArgs e)
    {
        ShellGlassPanel.UpdateSpecularPointer(e.GetPosition(ShellGlassPanel));
        _shellLiquidCapture.WakeActiveCadence();
    }

    private void OnSidebarMouseLeave(object sender, MouseEventArgs e) =>
        ShellGlassPanel.ClearSpecularPointer();

    public void InvalidateTab(string tabKey) => _lazyPages.Remove(tabKey);

    public void RefreshCurrentTab()
    {
        string active = GetActiveTabKey();
        _lazyPages.Remove(active);
        NavigateToTab(active);
    }

    public void FocusAndEditItem(string itemId)
    {
        SelectTab("Items");

        var item = _settingsService.Current.PinnedApps.FirstOrDefault(p => p.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            OpenItemEditOverlay(item);
        }
    }

    public void SelectTab(string tabKey)
    {
        switch (tabKey)
        {
            case "Look": TabLook.IsChecked = true; break;
            case "Dock": TabDock.IsChecked = true; break;
            case "Widgets": TabWidgets.IsChecked = true; break;
            case "Tray": TabTray.IsChecked = true; break;
            case "About": TabAbout.IsChecked = true; break;
            default: tabKey = "Items"; TabItems.IsChecked = true; break;
        }
        NavigateToTab(tabKey);
    }

    public void ShowOverlay(UIElement content)
    {
        OverlayHost.Content = content;
        OverlayDimLayer.Visibility = Visibility.Visible;

        if (GlassWindowHelper.AreAnimationsEnabled())
        {
            content.RenderTransformOrigin = new Point(0.5, 0.5);
            var tt = new TranslateTransform(0, 14);
            content.RenderTransform = tt;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            OverlayDimLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }
        else
        {
            OverlayDimLayer.Opacity = 1;
        }
    }

    public void CloseOverlay()
    {
        OverlayDimLayer.Visibility = Visibility.Collapsed;
        OverlayHost.Content = null;
    }

    public void ShowUndoToast(string message, Action undoAction)
    {
        _pendingUndoAction = undoAction;
        UndoToastText.Text = message;
        UndoToastBorder.Visibility = Visibility.Visible;
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    public void HideUndoToast()
    {
        _undoTimer.Stop();
        _pendingUndoAction = null;
        UndoToastBorder.Visibility = Visibility.Collapsed;
    }

    public void OpenItemEditOverlay(PinnedAppConfig item)
    {
        var editView = Settings.ItemEditOverlayBuilder.Build(this, item);
        ShowOverlay(editView);
    }

    public void OpenAddItemSheet()
    {
        var sheet = Settings.AddItemSheetBuilder.Build(this);
        ShowOverlay(sheet);
    }

    private void NavigateToTab(string tabKey)
    {
        if (!_lazyPages.TryGetValue(tabKey, out var page))
        {
            page = tabKey switch
            {
                "Items" => Settings.ItemsPageBuilder.Build(this),
                "Look" => Settings.LookPageBuilder.Build(this),
                "Dock" => Settings.DockPageBuilder.Build(this),
                "Widgets" => Settings.WidgetsPageBuilder.Build(this),
                "Tray" => Settings.TrayPageBuilder.Build(this),
                "About" => Settings.AboutPageBuilder.Build(this),
                _ => new TextBlock { Text = tabKey }
            };
            _lazyPages[tabKey] = page;
        }

        PageContentHost.Content = page;

        if (!string.Equals(_settingsService.Current.SettingsWindow.LastPage, tabKey, StringComparison.Ordinal))
        {
            _settingsService.Current.SettingsWindow.LastPage = tabKey;
            _settingsService.ScheduleDebouncedSave();
        }
    }

    private string GetActiveTabKey() =>
        TabLook.IsChecked == true ? "Look"
        : TabDock.IsChecked == true ? "Dock"
        : TabWidgets.IsChecked == true ? "Widgets"
        : TabTray.IsChecked == true ? "Tray"
        : TabAbout.IsChecked == true ? "About"
        : "Items";

    private void OnTabChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        CloseOverlay();
        NavigateToTab(GetActiveTabKey());
    }

    #region Sidebar Global Search & Jump-to-Row

    private void OnSidebarSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        string query = SidebarSearchBox.Text.Trim();
        bool hasQuery = !string.IsNullOrEmpty(query);
        SidebarSearchPlaceholder.Visibility = hasQuery ? Visibility.Collapsed : Visibility.Visible;
        SidebarSearchClearBtn.Visibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;
        SidebarTabsPanel.Visibility = hasQuery ? Visibility.Collapsed : Visibility.Visible;
        SidebarSearchResultsScroll.Visibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;

        SidebarSearchResultsPanel.Children.Clear();
        if (!hasQuery) return;

        var matches = SearchSettings(query);
        if (matches.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No matching settings",
                Margin = new Thickness(8, 12, 8, 0)
            };
            empty.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
            SidebarSearchResultsPanel.Children.Add(empty);
            return;
        }

        foreach (var entry in matches)
        {
            var captured = entry;
            var stack = new StackPanel();
            var lbl = new TextBlock
            {
                Text = captured.Label,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var pageCap = new TextBlock { Text = captured.PageKey, FontSize = 10.5 };
            pageCap.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

            stack.Children.Add(lbl);
            stack.Children.Add(pageCap);

            var btn = new Button
            {
                Content = stack,
                MinHeight = 38,
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(0, 0, 0, 4)
            };
            btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassListRowButtonStyle");
            btn.Click += (_, _) => JumpToSetting(captured);
            SidebarSearchResultsPanel.Children.Add(btn);
        }
    }

    private void OnSidebarSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var first = SearchSettings(SidebarSearchBox.Text).FirstOrDefault();
            if (!string.IsNullOrEmpty(first.Label))
            {
                e.Handled = true;
                JumpToSetting(first);
            }
        }
    }

    private void OnClearSidebarSearchClick(object sender, RoutedEventArgs e)
    {
        SidebarSearchBox.Text = string.Empty;
        SidebarSearchBox.Focus();
    }

    public void JumpToPageAndSetting(string pageKey, string matchText)
    {
        JumpToSetting(new SettingsSearchEntry(matchText, pageKey, matchText, string.Empty));
    }

    private void JumpToSetting(SettingsSearchEntry entry)
    {
        CloseOverlay();
        SidebarSearchBox.Text = string.Empty;
        SelectTab(entry.PageKey);

        Dispatcher.BeginInvoke(() =>
        {
            if (PageContentHost.Content is not DependencyObject pageRoot) return;
            var target = FindMatchingSettingElement(pageRoot, entry.MatchText);
            if (target is null) return;

            target.BringIntoView();
            PulseElementHighlight(target);
        }, DispatcherPriority.Loaded);
    }

    private static FrameworkElement? FindMatchingSettingElement(DependencyObject root, string matchText)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is CheckBox cb && cb.Content is string cbText && cbText.Contains(matchText, StringComparison.OrdinalIgnoreCase))
                return cb;
            if (child is Button btn && btn.Content is string btnText && btnText.Contains(matchText, StringComparison.OrdinalIgnoreCase))
                return btn;
            if (child is TextBlock tb && !string.IsNullOrEmpty(tb.Text) && tb.Text.Contains(matchText, StringComparison.OrdinalIgnoreCase))
                return tb;

            var nested = FindMatchingSettingElement(child, matchText);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static void PulseElementHighlight(FrameworkElement element)
    {
        if (!GlassWindowHelper.AreAnimationsEnabled()) return;
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(720) };
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.0)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.32, KeyTime.FromPercent(0.28)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.58)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.42, KeyTime.FromPercent(0.80)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0)));
        element.BeginAnimation(OpacityProperty, anim);
    }

    #endregion

    #region Window Controls & Frameless Resizing

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnResizeLeftDelta(object sender, DragDeltaEventArgs e)
    {
        double nextW = Math.Clamp(Width - e.HorizontalChange, MinWidth, 1400);
        double delta = Width - nextW;
        Left += delta;
        Width = nextW;
    }

    private void OnResizeRightDelta(object sender, DragDeltaEventArgs e) =>
        Width = Math.Clamp(Width + e.HorizontalChange, MinWidth, 1400);

    private void OnResizeTopDelta(object sender, DragDeltaEventArgs e)
    {
        double nextH = Math.Clamp(Height - e.VerticalChange, MinHeight, 980);
        double delta = Height - nextH;
        Top += delta;
        Height = nextH;
    }

    private void OnResizeBottomDelta(object sender, DragDeltaEventArgs e) =>
        Height = Math.Clamp(Height + e.VerticalChange, MinHeight, 980);

    private void OnResizeBottomRightDelta(object sender, DragDeltaEventArgs e)
    {
        Width = Math.Clamp(Width + e.HorizontalChange, MinWidth, 1400);
        Height = Math.Clamp(Height + e.VerticalChange, MinHeight, 980);
    }

    #endregion

    private void OnOverlayBackdropClick(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, OverlayDimLayer))
        {
            CloseOverlay();
        }
    }

    private void OnUndoToastClick(object sender, RoutedEventArgs e)
    {
        var action = _pendingUndoAction;
        HideUndoToast();
        action?.Invoke();
    }

    private void OnSettingsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (OverlayDimLayer.Visibility == Visibility.Visible) CloseOverlay();
            else if (!string.IsNullOrEmpty(SidebarSearchBox.Text)) SidebarSearchBox.Text = string.Empty;
            else Close();
        }
    }

    #region Drag-and-Drop Onto Settings Window (Not onto the Dock!)

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            DropOverlay.Visibility = Visibility.Visible;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnWindowDragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

        bool addedAny = false;
        string? duplicateId = null;

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;

            var existing = _settingsService.Current.PinnedApps
                .FirstOrDefault(p => p.TargetPath.Equals(rawPath, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                duplicateId = existing.Id;
                continue;
            }

            var type = SettingsService.InferItemType(rawPath);
            string name = type == DockItemType.Folder
                ? new System.IO.DirectoryInfo(rawPath).Name
                : System.IO.Path.GetFileNameWithoutExtension(rawPath);

            if (string.IsNullOrWhiteSpace(name)) name = rawPath;

            _settingsService.Current.PinnedApps.Add(new PinnedAppConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                Type = type,
                Name = name,
                TargetPath = rawPath,
                Visible = true,
                Source = "user"
            });
            addedAny = true;
        }

        SelectTab("Items");
        if (addedAny)
        {
            NotifyDockLive("Items", saveNow: true);
            InvalidateTab("Items");
            NavigateToTab("Items");
        }
        else if (duplicateId is not null)
        {
            Settings.ItemsPageBuilder.HighlightItemId = duplicateId;
            InvalidateTab("Items");
            NavigateToTab("Items");
        }

        e.Handled = true;
    }

    #endregion
}
