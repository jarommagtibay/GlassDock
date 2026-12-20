using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Services;

namespace GlassDock.Views;

/// <summary>
/// Minimal, calm 760x520 Liquid Glass Settings window with lazy-loaded tabs
/// (Items, Look, Dock, Widgets, About), Undo toast, sliding Add sheet,
/// Item Edit popup, and drag-and-drop onto Settings.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly IconCacheService _iconCache;
    private readonly IReadOnlyList<WidgetDescriptor> _availableWidgets;
    private readonly Action<string> _onChanged;
    private readonly Dictionary<string, UIElement> _lazyPages = new(StringComparer.OrdinalIgnoreCase);

    private readonly DispatcherTimer _undoTimer;
    private readonly DesktopBackdropCaptureService _shellLiquidCapture;
    private Action? _pendingUndoAction;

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

        HotkeyHintText.Text = _settingsService.Current.Behavior.SettingsHotkey;

        _undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _undoTimer.Tick += (_, _) => HideUndoToast();

        _shellLiquidCapture = new DesktopBackdropCaptureService(this, GetShellScreenRectPx, freezeOnOpenMode: true);
        _shellLiquidCapture.FrameUpdated += OnShellLiquidFrameUpdated;
        _shellLiquidCapture.CaptureFailed += _ => ShellGlassPanel.DisableLiquidGlass();

        Loaded += (_, _) =>
        {
            NavigateToTab("Items");
            SyncShellLiquidGlass();
        };
        LocationChanged += (_, _) => _shellLiquidCapture.ForceRecaptureOnce();
        Closed += (_, _) =>
        {
            _undoTimer.Stop();
            _shellLiquidCapture.Dispose();
        };
        PreviewKeyDown += OnSettingsKeyDown;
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
        TabItems.IsChecked = true;
        NavigateToTab("Items");

        var item = _settingsService.Current.PinnedApps.FirstOrDefault(p => p.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            OpenItemEditOverlay(item);
        }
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
                "About" => Settings.AboutPageBuilder.Build(this),
                _ => new TextBlock { Text = tabKey }
            };
            _lazyPages[tabKey] = page;
        }

        PageContentHost.Content = page;
    }

    private string GetActiveTabKey() =>
        TabLook.IsChecked == true ? "Look"
        : TabDock.IsChecked == true ? "Dock"
        : TabWidgets.IsChecked == true ? "Widgets"
        : TabAbout.IsChecked == true ? "About"
        : "Items";

    private void OnTabChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        CloseOverlay();
        NavigateToTab(GetActiveTabKey());
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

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

        TabItems.IsChecked = true;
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
