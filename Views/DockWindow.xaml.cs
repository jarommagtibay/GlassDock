using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Services;
using GlassDock.Widgets.Clipboard;
using GlassDock.Widgets.Clock;
using GlassDock.Widgets.Media;
using GlassDock.Widgets.Notes;
using GlassDock.Widgets.Pomodoro;
using GlassDock.Widgets.QuickSettings;
using GlassDock.Widgets.Stacks;
using GlassDock.Widgets.SystemMonitor;
using GlassDock.Widgets.Weather;
using Microsoft.Win32;

namespace GlassDock.Views;

public partial class DockWindow : Window
{
    private const double SideMarginDip = 48.0;
    private const double TopHeadroomDip = 72.0;
    private const double BottomShadowMarginDip = 44.0;
    private const string InternalDragFormat = "GlassDock.PinnedApp";
    private const int QuickLauncherHotkeyId = 0x4744;

    private readonly DockConfig _config;
    private readonly ConfigService _configService;
    private readonly ThemeService _themeService;
    private readonly IconCacheService _iconCacheService;
    private readonly DockBackdropWindow _backdropWindow;
    private readonly DockAnimationController _animationController = new();
    private readonly RunningAppsService _runningAppsService;
    private readonly AppBarHelper _appBarHelper = new();
    private readonly AutoHideController _autoHideController;
    private readonly WidgetManager _widgetManager = new();
    private readonly int _monitorIndex;
    private readonly bool _isPrimaryInstance;

    private HwndSource? _hwndSource;
    private WidgetPopupWindow? _activeWidgetPopup;
    private QuickLauncherWindow? _quickLauncher;
    private SettingsWindow? _settingsWindow;
    private bool _hotkeyRegistered;
    private bool _isClosing;
    private bool _isSyncingPosition;
    private bool _isAutoHidden;
    private bool _isContextMenuOpen;
    private Point _dragStartPoint;
    private DockItemModel? _dragCandidate;
    private bool _dragInProgress;

    public ObservableCollection<DockItemModel> PinnedItems { get; } = [];
    public ObservableCollection<DockItemModel> RunningItems { get; } = [];
    public ObservableCollection<DockWidgetSlot> WidgetSlots { get; } = [];
    public ObservableCollection<DockItemModel> SystemItems { get; } = [];

    public static readonly DependencyProperty IconSizeProperty =
        DependencyProperty.Register(
            nameof(IconSize),
            typeof(double),
            typeof(DockWindow),
            new PropertyMetadata(48.0));

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public static readonly DependencyProperty DockOrientationProperty =
        DependencyProperty.Register(
            nameof(DockOrientation),
            typeof(Orientation),
            typeof(DockWindow),
            new PropertyMetadata(Orientation.Horizontal));

    public Orientation DockOrientation
    {
        get => (Orientation)GetValue(DockOrientationProperty);
        set => SetValue(DockOrientationProperty, value);
    }

    public static readonly DependencyProperty UseUniformIconPlatesProperty =
        DependencyProperty.Register(
            nameof(UseUniformIconPlates),
            typeof(bool),
            typeof(DockWindow),
            new PropertyMetadata(true));

    public bool UseUniformIconPlates
    {
        get => (bool)GetValue(UseUniformIconPlatesProperty);
        set => SetValue(UseUniformIconPlatesProperty, value);
    }

    public DockWindow(
        DockConfig config,
        ConfigService configService,
        ThemeService themeService,
        IconCacheService iconCacheService,
        int monitorIndex = 0,
        bool isPrimaryInstance = true)
    {
        _config = config;
        _configService = configService;
        _themeService = themeService;
        _iconCacheService = iconCacheService;
        _monitorIndex = monitorIndex;
        _isPrimaryInstance = isPrimaryInstance;
        _backdropWindow = new DockBackdropWindow();
        _runningAppsService = new RunningAppsService(Dispatcher);
        _autoHideController = new AutoHideController(
            Dispatcher,
            GetDockPillScreenRectPx,
            () => GetAssignedMonitorRects().MonitorBoundsPx,
            () => _config.Behavior.Position,
            () => IsMouseOver,
            () => _isContextMenuOpen || HasActiveWidgetPopup);

        InitializeComponent();

        IconSize = _config.Appearance.IconSize;
        UseUniformIconPlates = _config.Appearance.UniformIconPlates;
        _animationController.Configure(_config.Appearance.IconSize, _config.Appearance.MagnificationScale);
        ApplyCornerRadius(_config.Appearance.CornerRadius);
        ApplyDockOrientation();
#if DEBUG
        StyleGalleryMenuItem.Visibility = Visibility.Visible;
#endif

        PinnedAppsItemsControl.ItemsSource = PinnedItems;
        RunningAppsItemsControl.ItemsSource = RunningItems;
        WidgetsItemsControl.ItemsSource = WidgetSlots;
        SystemItemsControl.ItemsSource = SystemItems;

        RegisterWidgets();

        Loaded += OnLoaded;
        SizeChanged += OnDockSizeChanged;
        Closed += OnDockClosed;

        _themeService.ThemeChanged += OnThemeChanged;
        _runningAppsService.RunningAppsChanged += OnRunningAppsChanged;
        _autoHideController.HiddenStateChanged += OnAutoHideStateChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    private bool HasActiveWidgetPopup { get; set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowBackdropHelper.ApplyDockWindowStyles(this, clickThrough: false);

        _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
        _hwndSource?.AddHook(WndProc);

        // Register global Alt+Space hotkey on the primary dock instance only
        if (_isPrimaryInstance && _hwndSource is not null)
        {
            _hotkeyRegistered = NativeMethods.RegisterHotKey(
                _hwndSource.Handle,
                QuickLauncherHotkeyId,
                NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
                NativeMethods.VK_SPACE);

            if (!_hotkeyRegistered)
            {
                Logger.Warn("Could not register Alt+Space hotkey (may already be in use by another app).");
            }
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            PopulateStaticItems();
            SyncWidgetsFromConfig();
            ApplyTheme(_themeService.CurrentPalette);

            // Wait for layout pass to measure exact pill size before positioning & syncing backdrop.
            await Dispatcher.InvokeAsync(PositionDockAndSyncBackdrop, System.Windows.Threading.DispatcherPriority.Loaded);

            // Load icons asynchronously without blocking the UI thread.
            await LoadAllIconsAsync();

            // Apply Stage 4 behavior settings (taskbar hide, AppBar, auto-hide).
            ApplyBehaviorSettings();

            // Start event-driven Win32 running-window tracking.
            _runningAppsService.Start();

            // Trim startup working set once after initial load to keep idle RAM lean.
            TrimWorkingSetOnce();
        }
        catch (Exception ex)
        {
            Logger.Error("Error during DockWindow initialization.", ex);
        }
    }

    private void PopulateStaticItems()
    {
        PinnedItems.Clear();
        foreach (var app in _config.PinnedApps)
        {
            PinnedItems.Add(new DockItemModel
            {
                Id = app.Id,
                Kind = DockItemKind.PinnedApp,
                IsPinned = true,
                Name = app.Name,
                TargetPath = app.TargetPath,
                Arguments = app.Arguments,
                IconPath = app.IconPath,
                IsUwp = app.IsUwp
            });
        }

        SystemItems.Clear();

        string downloadsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");

        SystemItems.Add(new DockItemModel
        {
            Id = "system-downloads",
            Kind = DockItemKind.SystemStack,
            Name = "Downloads",
            TargetPath = downloadsPath
        });

        SystemItems.Add(new DockItemModel
        {
            Id = "system-recycle-bin",
            Kind = DockItemKind.SystemStack,
            Name = "Recycle Bin",
            TargetPath = "shell:RecycleBinFolder"
        });
    }

    private async Task LoadAllIconsAsync()
    {
        var allItems = PinnedItems.Concat(SystemItems).ToList();

        // Extract DPI-aware icon size (at least 96px so icons remain sharp even at 1.6x magnification).
        var dpi = VisualTreeHelper.GetDpi(this);
        int extractPx = Math.Max(96, (int)Math.Ceiling(IconSize * 1.6 * Math.Max(dpi.DpiScaleX, dpi.DpiScaleY)));

        var tasks = allItems.Select(async item =>
        {
            string iconSourcePath = !string.IsNullOrWhiteSpace(item.IconPath)
                ? item.IconPath
                : item.TargetPath;

            var icon = await _iconCacheService.GetIconAsync(iconSourcePath, item.Name, extractPx);
            if (!_isClosing)
            {
                await Dispatcher.InvokeAsync(() => item.Icon = icon);
            }
        });

        await Task.WhenAll(tasks);
    }

    private void ApplyCornerRadius(double radius)
    {
        DockPillBorder.CornerRadius = new CornerRadius(radius);
    }

    private void OnThemeChanged(object? sender, DockThemePalette palette)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyTheme(palette);
        }
        else
        {
            Dispatcher.BeginInvoke(() => ApplyTheme(palette));
        }
    }

    private void ApplyTheme(DockThemePalette palette)
    {
        if (_isClosing) return;

        ToggleTransparencyMenuItem.Header = _config.Appearance.ReducedTransparency
            ? "Reduced Transparency (On)"
            : "Reduced Transparency (Off)";

        bool wantAcrylic = palette.EffectiveQuality == GlassQuality.High;
        bool acrylicEnabled = _backdropWindow.SetAcrylicEnabled(wantAcrylic, palette.AcrylicTintColor);

        if (wantAcrylic && !acrylicEnabled)
        {
            Logger.Warn("Acrylic blur could not be activated; falling back to Low quality solid glass.");
            var fallback = ThemeService.BuildPalette(_config.Appearance, forceQuality: GlassQuality.Low);
            DockPillBorder.TintOverrideBrush = fallback.GlassTintBrush;
        }
        else
        {
            DockPillBorder.TintOverrideBrush = null;
        }

        SyncBackdropToPill();
    }

    private void OnDockSizeChanged(object sender, SizeChangedEventArgs e)
    {
        PositionDockAndSyncBackdrop();
        _animationController.RefreshSlotCenters(DockContentPanel);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(PositionDockAndSyncBackdrop);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        PositionDockAndSyncBackdrop();
    }

    private void PositionDockAndSyncBackdrop()
    {
        if (_isClosing || !IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        if (_isSyncingPosition) return;
        _isSyncingPosition = true;

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            var (workAreaPx, monitorBoundsPx) = GetAssignedMonitorRects();
            var anchorPx = (_config.Behavior.HideWindowsTaskbar || _config.Behavior.ReserveScreenSpace)
                ? monitorBoundsPx
                : workAreaPx;

            double workLeftDip = anchorPx.Left / dpiX;
            double workTopDip = anchorPx.Top / dpiY;
            double workWidthDip = anchorPx.Width / dpiX;
            double workHeightDip = anchorPx.Height / dpiY;
            double workRightDip = anchorPx.Right / dpiX;
            double workBottomDip = anchorPx.Bottom / dpiY;

            double pillWidthDip = DockPillBorder.ActualWidth;
            double pillHeightDip = DockPillBorder.ActualHeight;
            if (pillWidthDip <= 0 || pillHeightDip <= 0) return;

            double edgeMarginDip = _config.Appearance.ScreenEdgeMargin;

            double pillLeftDip;
            double pillTopDip;

            switch (_config.Behavior.Position)
            {
                case DockPosition.Left:
                    pillLeftDip = workLeftDip + edgeMarginDip;
                    pillTopDip = workTopDip + ((workHeightDip - pillHeightDip) / 2.0);
                    break;
                case DockPosition.Right:
                    pillLeftDip = workRightDip - edgeMarginDip - pillWidthDip;
                    pillTopDip = workTopDip + ((workHeightDip - pillHeightDip) / 2.0);
                    break;
                default:
                    pillLeftDip = workLeftDip + ((workWidthDip - pillWidthDip) / 2.0);
                    pillTopDip = workBottomDip - edgeMarginDip - pillHeightDip;
                    break;
            }

            // Snap window placement to physical pixels to eliminate sub-pixel blur.
            double windowLeftDip = Math.Round((pillLeftDip - SideMarginDip) * dpiX) / dpiX;
            double windowTopDip = Math.Round((pillTopDip - TopHeadroomDip) * dpiY) / dpiY;

            if (Math.Abs(Left - windowLeftDip) > 0.25)
            {
                Left = windowLeftDip;
            }

            if (Math.Abs(Top - windowTopDip) > 0.25)
            {
                Top = windowTopDip;
            }

            SyncBackdropToPill();
        }
        finally
        {
            _isSyncingPosition = false;
        }
    }

    private void SyncBackdropToPill()
    {
        if (_isClosing || !IsLoaded || _isAutoHidden || !_backdropWindow.IsAcrylicActive)
        {
            return;
        }

        double pillWidthDip = DockPillBorder.ActualWidth;
        double pillHeightDip = DockPillBorder.ActualHeight;
        if (pillWidthDip <= 0 || pillHeightDip <= 0) return;

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Point pillTopLeftPx = DockPillBorder.PointToScreen(new Point(0, 0));

            int xPx = (int)Math.Round(pillTopLeftPx.X);
            int yPx = (int)Math.Round(pillTopLeftPx.Y);
            int widthPx = (int)Math.Round(pillWidthDip * dpi.DpiScaleX);
            int heightPx = (int)Math.Round(pillHeightDip * dpi.DpiScaleY);
            int cornerRadiusPx = (int)Math.Round(_config.Appearance.CornerRadius * dpi.DpiScaleX);

            _backdropWindow.SyncToDockPill(this, xPx, yPx, widthPx, heightPx, cornerRadiusPx);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to sync acrylic backdrop to dock pill.", ex);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_WINDOWPOSCHANGED && !_isSyncingPosition && _backdropWindow.IsAcrylicActive && !_isAutoHidden)
        {
            SyncBackdropToPill();
        }
        else if (msg == _appBarHelper.CallbackMessageId && wParam.ToInt32() == NativeMethods.ABN_POSCHANGED)
        {
            Dispatcher.BeginInvoke(UpdateAppBarReservation);
        }
        else if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == QuickLauncherHotkeyId)
        {
            handled = true;
            Dispatcher.BeginInvoke(ToggleQuickLauncher);
        }

        return IntPtr.Zero;
    }

    public void ApplyBehaviorSettings()
    {
        if (_isClosing) return;

        if (_isPrimaryInstance)
        {
            // Taskbar hide/restore (crash-safe via TaskbarHelper)
            TaskbarHelper.SetTaskbarHidden(_config.Behavior.HideWindowsTaskbar);
        }

        // AppBar space reservation (mutually exclusive with AutoHide)
        if (_config.Behavior.ReserveScreenSpace && _config.Behavior.AutoHide)
        {
            _config.Behavior.AutoHide = false;
        }

        ApplyDockOrientation();
        if (_isPrimaryInstance)
        {
            UpdateAppBarReservation();
        }
        _autoHideController.SetEnabled(_config.Behavior.AutoHide);
        UpdateBehaviorMenuHeaders();
        PositionDockAndSyncBackdrop();
    }

    public void ReloadFromConfig()
    {
        if (_isClosing) return;

        IconSize = _config.Appearance.IconSize;
        UseUniformIconPlates = _config.Appearance.UniformIconPlates;
        _animationController.Configure(_config.Appearance.IconSize, _config.Appearance.MagnificationScale);
        ApplyCornerRadius(_config.Appearance.CornerRadius);

        PopulateStaticItems();
        SyncWidgetsFromConfig();
        ApplyBehaviorSettings();
        _ = LoadAllIconsAsync();
        _runningAppsService.RefreshNow();
    }

    private void ApplyDockOrientation()
    {
        bool isVertical = _config.Behavior.Position is DockPosition.Left or DockPosition.Right;
        DockOrientation = isVertical ? Orientation.Vertical : Orientation.Horizontal;

        if (isVertical)
        {
            DockSeparatorBorder.Width = 38;
            DockSeparatorBorder.Height = 1;
            DockSeparatorBorder.Margin = new Thickness(0, 6, 0, 6);
        }
        else
        {
            DockSeparatorBorder.Width = 1;
            DockSeparatorBorder.Height = 38;
            DockSeparatorBorder.Margin = new Thickness(6, 0, 6, 6);
        }
    }

    private (NativeMethods.RECT WorkAreaPx, NativeMethods.RECT MonitorBoundsPx) GetAssignedMonitorRects()
    {
        var monitors = MonitorHelper.GetAllMonitors();
        if (_monitorIndex >= 0 && _monitorIndex < monitors.Count)
        {
            var m = monitors[_monitorIndex];
            return (m.WorkAreaPx, m.MonitorBoundsPx);
        }

        return WindowBackdropHelper.GetPrimaryMonitorRects();
    }

    private void UpdateBehaviorMenuHeaders()
    {
        ToggleAutoHideMenuItem.Header = _config.Behavior.AutoHide ? "Auto-Hide Dock (On)" : "Auto-Hide Dock (Off)";
        ToggleAppBarMenuItem.Header = _config.Behavior.ReserveScreenSpace ? "Reserve Screen Space (On)" : "Reserve Screen Space (Off)";
        ToggleHideTaskbarMenuItem.Header = _config.Behavior.HideWindowsTaskbar ? "Hide Windows Taskbar (On)" : "Hide Windows Taskbar (Off)";
    }

    private void UpdateAppBarReservation()
    {
        if (_isClosing || !IsLoaded) return;

        if (!_config.Behavior.ReserveScreenSpace)
        {
            _appBarHelper.Unregister();
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var (_, monBoundsPx) = WindowBackdropHelper.GetPrimaryMonitorRects();
        double pillThicknessDip = (DockPillBorder.ActualHeight > 0 ? DockPillBorder.ActualHeight : IconSize + 20.0)
                                + _config.Appearance.ScreenEdgeMargin + 6.0;
        int thicknessPx = (int)Math.Round(pillThicknessDip * dpi.DpiScaleY);

        _appBarHelper.RegisterOrUpdate(hwnd, _config.Behavior.Position, monBoundsPx, thicknessPx);
    }

    private NativeMethods.RECT GetDockPillScreenRectPx()
    {
        if (!IsLoaded || DockPillBorder.ActualWidth <= 0 || DockPillBorder.ActualHeight <= 0)
        {
            return default;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        // Compute un-slid resting screen rect even while currently hidden
        Point topLeft = DockPillBorder.PointToScreen(new Point(0, -DockSlideTransform.Y));
        int w = (int)Math.Round(DockPillBorder.ActualWidth * dpi.DpiScaleX);
        int h = (int)Math.Round(DockPillBorder.ActualHeight * dpi.DpiScaleY);

        return new NativeMethods.RECT
        {
            Left = (int)Math.Round(topLeft.X),
            Top = (int)Math.Round(topLeft.Y),
            Right = (int)Math.Round(topLeft.X) + w,
            Bottom = (int)Math.Round(topLeft.Y) + h
        };
    }

    private void OnAutoHideStateChanged(object? sender, bool hide)
    {
        if (_isClosing) return;

        _isAutoHidden = hide;

        if (hide)
        {
            _animationController.EndPointerHover();
            if (_backdropWindow.IsVisible) _backdropWindow.Hide();
        }

        bool isVertical = _config.Behavior.Position is DockPosition.Left or DockPosition.Right;
        double slideDistance = isVertical
            ? (DockPillBorder.ActualWidth > 0 ? DockPillBorder.ActualWidth : 72.0) + _config.Appearance.ScreenEdgeMargin + SideMarginDip + 12.0
            : (DockPillBorder.ActualHeight > 0 ? DockPillBorder.ActualHeight : 72.0) + _config.Appearance.ScreenEdgeMargin + BottomShadowMarginDip + 12.0;

        if (_config.Behavior.Position == DockPosition.Left) slideDistance = -slideDistance;

        var targetProp = isVertical ? TranslateTransform.XProperty : TranslateTransform.YProperty;
        if (isVertical) DockSlideTransform.Y = 0; else DockSlideTransform.X = 0;

        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            DockSlideTransform.BeginAnimation(targetProp, null);
            if (isVertical) DockSlideTransform.X = hide ? slideDistance : 0.0;
            else DockSlideTransform.Y = hide ? slideDistance : 0.0;

            if (!hide && _themeService.CurrentPalette.EffectiveQuality == GlassQuality.High)
            {
                _backdropWindow.SetAcrylicEnabled(true, _themeService.CurrentPalette.AcrylicTintColor);
                SyncBackdropToPill();
            }
            return;
        }

        var anim = new DoubleAnimation
        {
            To = hide ? slideDistance : 0.0,
            Duration = TimeSpan.FromMilliseconds(hide ? 260 : 220),
            EasingFunction = new CubicEase { EasingMode = hide ? EasingMode.EaseInOut : EasingMode.EaseOut }
        };

        anim.Completed += (_, _) =>
        {
            if (_isClosing) return;
            if (!hide && _themeService.CurrentPalette.EffectiveQuality == GlassQuality.High)
            {
                _backdropWindow.SetAcrylicEnabled(true, _themeService.CurrentPalette.AcrylicTintColor);
                SyncBackdropToPill();
            }
        };

        DockSlideTransform.BeginAnimation(targetProp, anim);
    }

    private void OnOpenStyleGalleryClick(object sender, RoutedEventArgs e)
    {
        (Application.Current as App)?.OpenStyleGallery();
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_settingsWindow is not null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _config,
            _configService,
            _widgetManager.AvailableWidgets,
            () => (Application.Current as App)?.RefreshAllDocksFromSettings());

        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private void OnOpenQuickLauncherClick(object sender, RoutedEventArgs e)
    {
        ToggleQuickLauncher();
    }

    private async void OnToggleAutoHideClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _config.Behavior.AutoHide = !_config.Behavior.AutoHide;
            if (_config.Behavior.AutoHide) _config.Behavior.ReserveScreenSpace = false;
            ApplyBehaviorSettings();
            await _configService.SaveAsync(_config);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed toggling Auto-Hide.", ex);
        }
    }

    private async void OnToggleAppBarClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _config.Behavior.ReserveScreenSpace = !_config.Behavior.ReserveScreenSpace;
            if (_config.Behavior.ReserveScreenSpace) _config.Behavior.AutoHide = false;
            ApplyBehaviorSettings();
            await _configService.SaveAsync(_config);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed toggling AppBar reservation.", ex);
        }
    }

    private async void OnToggleHideTaskbarClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _config.Behavior.HideWindowsTaskbar = !_config.Behavior.HideWindowsTaskbar;
            ApplyBehaviorSettings();
            await _configService.SaveAsync(_config);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed toggling Hide Windows Taskbar.", ex);
        }
    }

    private static void TrimWorkingSetOnce()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            using var proc = Process.GetCurrentProcess();
            NativeMethods.SetProcessWorkingSetSize(proc.Handle, new IntPtr(-1), new IntPtr(-1));
        }
        catch
        {
            // Non-critical optimization.
        }
    }

    private void OnDockItemLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement slot) return;

        if (slot.ToolTip is ToolTip tip)
        {
            tip.CustomPopupPlacementCallback = (popupSize, targetSize, offset) =>
                CenterToolTipAboveIcon(popupSize, targetSize, offset);
        }

        if (slot.DataContext is not null && FindDescendantByName(slot, "IconVisualHost") is UIElement host)
        {
            var (scale, translate) = AttachMutableTransforms(host);
            _animationController.RegisterSlot(slot.DataContext, slot, scale, translate);
            _animationController.RefreshSlotCenters(DockContentPanel);
        }
    }

    private void OnDockItemKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: DockItemModel item } anchor)
            {
                ActivateDockItem(anchor, item);
            }
        }
    }

    private void OnWidgetKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: DockWidgetSlot slot } anchor)
            {
                OpenWidgetSlotPopup(anchor, slot);
            }
        }
    }

    private static FrameworkElement? FindDescendantByName(DependencyObject parent, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            var nested = FindDescendantByName(child, name);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void OnDockItemUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: not null } slot)
        {
            _animationController.UnregisterSlot(slot.DataContext);
        }
    }

    private void RegisterWidgets()
    {
        _widgetManager.Register(new WidgetDescriptor(
            "clock",
            "Clock & Calendar",
            "Live time tile with an interactive month calendar popup.",
            () => new ClockWidget(_config)));

        _widgetManager.Register(new WidgetDescriptor(
            "media",
            "Spotify & Media",
            "Now playing info, album art, equalizer, and media transport controls.",
            () => new MediaWidget(_config)));

        _widgetManager.Register(new WidgetDescriptor(
            "quicksettings",
            "Quick Settings",
            "Volume, brightness (if supported), Wi-Fi, Bluetooth, and battery.",
            () => new QuickSettingsWidget()));

        _widgetManager.Register(new WidgetDescriptor(
            "weather",
            "Weather",
            "Live temperature and 3-day forecast via Open-Meteo.",
            () => new WeatherWidget(_config)));

        _widgetManager.Register(new WidgetDescriptor(
            "notes",
            "Sticky Notes",
            "Multi-note editor autosaved locally to JSON.",
            () => new StickyNotesWidget()));

        _widgetManager.Register(new WidgetDescriptor(
            "clipboard",
            "Clipboard History",
            "Captures the last 15 copied text snippets with one-click copy back.",
            () => new ClipboardWidget()));

        _widgetManager.Register(new WidgetDescriptor(
            "pomodoro",
            "Pomodoro Timer",
            "25/5 focus timer with dock progress ring and completion alert.",
            () => new PomodoroWidget(_config)));

        _widgetManager.Register(new WidgetDescriptor(
            "sysmon",
            "System Monitor",
            "Live CPU, RAM, and network speed sparkline graphs.",
            () => new SystemMonitorWidget()));
    }

    public void ToggleQuickLauncher()
    {
        if (_isClosing) return;
        _quickLauncher ??= new QuickLauncherWindow(_config, _iconCacheService);
        _quickLauncher.ToggleOpen();
    }

    public void SyncWidgetsFromConfig()
    {
        if (_isClosing) return;

        CloseActiveWidgetPopup();
        var active = _widgetManager.SyncEnabledWidgets(_config.EnabledWidgets);

        WidgetSlots.Clear();
        foreach (var slot in active)
        {
            WidgetSlots.Add(slot);
        }
    }

    private void OnWidgetItemLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement slot) return;

        if (slot.ToolTip is ToolTip tip)
        {
            tip.CustomPopupPlacementCallback = CenterToolTipAboveIcon;
        }

        if (slot.DataContext is not null && FindDescendantViewbox(slot) is { } vb)
        {
            var (scale, translate) = AttachMutableTransforms(vb);
            _animationController.RegisterSlot(slot.DataContext, slot, scale, translate);
            _animationController.RefreshSlotCenters(DockContentPanel);
        }
    }

    private static (ScaleTransform Scale, TranslateTransform Translate) AttachMutableTransforms(UIElement target)
    {
        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        target.RenderTransform = group;
        return (scale, translate);
    }

    private void OnWidgetItemUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: not null } slot)
        {
            _animationController.UnregisterSlot(slot.DataContext);
        }
    }

    private void OnWidgetLeftClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.DataContext is not DockWidgetSlot slot)
        {
            return;
        }

        e.Handled = true;
        OpenWidgetSlotPopup(anchor, slot);
    }

    private void OpenWidgetSlotPopup(FrameworkElement anchor, DockWidgetSlot slot)
    {
        _animationController.TriggerBounce(slot);

        // Toggle closed if clicking the already-open widget
        if (_activeWidgetPopup is not null && _activeWidgetPopup.OwnerWidgetId == slot.Id)
        {
            CloseActiveWidgetPopup();
            return;
        }

        CloseActiveWidgetPopup();

        UIElement? content = slot.SafeCreatePopup();
        if (content is null) return;

        HasActiveWidgetPopup = true;
        slot.SafeNotifyPopupOpened();

        WidgetPopupWindow? popup = null;
        EventHandler syncDecoration = (_, _) =>
        {
            if (popup is not null)
            {
                Dispatcher.BeginInvoke(() => popup.UpdateDecoration(slot.Widget.PopupTintBrush, slot.Widget.PopupBackdropImage));
            }
        };
        slot.Widget.Updated += syncDecoration;

        popup = new WidgetPopupWindow(
            slot.Id,
            slot.Title,
            content,
            () =>
            {
                slot.Widget.Updated -= syncDecoration;
                slot.SafeNotifyPopupClosed();
                if (ReferenceEquals(_activeWidgetPopup, null) || _activeWidgetPopup.OwnerWidgetId == slot.Id)
                {
                    _activeWidgetPopup = null;
                    HasActiveWidgetPopup = false;
                }
            },
            slot.Widget.PopupTintBrush,
            slot.Widget.PopupBackdropImage);

        _activeWidgetPopup = popup;
        popup.ShowAnchoredTo(anchor, _config.Behavior.Position);
    }

    private void CloseActiveWidgetPopup()
    {
        if (_activeWidgetPopup is not null)
        {
            var popup = _activeWidgetPopup;
            _activeWidgetPopup = null;
            HasActiveWidgetPopup = false;
            popup.SafeClose();
        }
    }

    private static Viewbox? FindDescendantViewbox(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Viewbox vb) return vb;
            var nested = FindDescendantViewbox(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void OnDockPointerMove(object sender, MouseEventArgs e)
    {
        Point pos = e.GetPosition(DockContentPanel);
        _animationController.UpdatePointer(pos.X, DockContentPanel);
    }

    private void OnDockPointerLeave(object sender, MouseEventArgs e)
    {
        _animationController.EndPointerHover();
    }

    private void OnDockItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DockItemModel item } && item.IsPinned)
        {
            _dragStartPoint = e.GetPosition(this);
            _dragCandidate = item;
            _dragInProgress = false;
        }
    }

    private async void OnDockItemMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null || _dragInProgress || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance * 1.5
            && Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance * 1.5)
        {
            return;
        }

        _dragInProgress = true;
        var draggedItem = _dragCandidate;
        _dragCandidate = null;

        try
        {
            var data = new DataObject(InternalDragFormat, draggedItem);
            var effect = DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);

            // Drag out of dock to remove (macOS-style)
            if (effect == DragDropEffects.None && draggedItem.IsPinned)
            {
                Point releasePt = Mouse.GetPosition(DockPillBorder);
                bool outsideHoriz = releasePt.X < -48 || releasePt.X > DockPillBorder.ActualWidth + 48;
                bool outsideVert = releasePt.Y < -52 || releasePt.Y > DockPillBorder.ActualHeight + 48;

                if (outsideHoriz || outsideVert)
                {
                    await UnpinItemAsync(draggedItem);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Error during dock drag operation.", ex);
        }
        finally
        {
            _dragInProgress = false;
            _animationController.EndPointerHover();
        }
    }

    private void OnDockItemLeftClick(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        if (_dragInProgress) return;

        if (sender is FrameworkElement { DataContext: DockItemModel item } anchor)
        {
            ActivateDockItem(anchor, item);
        }
    }

    private void ActivateDockItem(FrameworkElement anchor, DockItemModel item)
    {
        if (item.Kind == DockItemKind.SystemStack)
        {
            _animationController.TriggerBounce(item);

            if (item.Id == "system-downloads")
            {
                OpenDownloadsStack(anchor, item.TargetPath);
                return;
            }

            RunningAppsService.LaunchItem(item);
            return;
        }

        bool launched = _runningAppsService.HandleDockItemClick(item);
        if (launched)
        {
            _animationController.TriggerBounce(item);
        }
    }

    private void OpenDownloadsStack(FrameworkElement anchor, string downloadsPath)
    {
        if (_activeWidgetPopup is not null && _activeWidgetPopup.OwnerWidgetId == "stack-downloads")
        {
            CloseActiveWidgetPopup();
            return;
        }

        CloseActiveWidgetPopup();

        HasActiveWidgetPopup = true;
        WidgetPopupWindow? popupRef = null;
        var view = DownloadsStackPopup.CreateView(downloadsPath, _iconCacheService, () => popupRef?.SafeClose());

        popupRef = new WidgetPopupWindow("stack-downloads", "Downloads", view, () =>
        {
            if (ReferenceEquals(_activeWidgetPopup, null) || _activeWidgetPopup.OwnerWidgetId == "stack-downloads")
            {
                _activeWidgetPopup = null;
                HasActiveWidgetPopup = false;
            }
        });

        _activeWidgetPopup = popupRef;
        popupRef.ShowAnchoredTo(anchor, _config.Behavior.Position);
    }

    private void OnDockItemRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DockItemModel item }) return;

        if (item.Kind == DockItemKind.SystemStack)
        {
            if (item.Id == "system-recycle-bin")
            {
                e.Handled = true;
                var rbMenu = new ContextMenu { Style = (Style)Application.Current.Resources["GlassContextMenuStyle"] };
                var itemStyle = (Style)Application.Current.Resources["GlassMenuItemStyle"];

                var openBin = new MenuItem { Header = "Open Recycle Bin", Style = itemStyle };
                openBin.Click += (_, _) => RunningAppsService.LaunchItem(item);
                rbMenu.Items.Add(openBin);

                var emptyBin = new MenuItem { Header = "Empty Recycle Bin", Style = itemStyle };
                emptyBin.Click += (_, _) =>
                {
                    try
                    {
                        var hwnd = new WindowInteropHelper(this).Handle;
                        NativeMethods.SHEmptyRecycleBin(hwnd, null, 0);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Failed to empty Recycle Bin.", ex);
                    }
                };
                rbMenu.Items.Add(emptyBin);

                rbMenu.Opened += (_, _) => _isContextMenuOpen = true;
                rbMenu.Closed += (_, _) => _isContextMenuOpen = false;
                rbMenu.PlacementTarget = sender as UIElement;
                rbMenu.IsOpen = true;
            }
            return;
        }

        e.Handled = true;
        var menu = BuildItemContextMenu(item);
        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) => _isContextMenuOpen = false;
        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private ContextMenu BuildItemContextMenu(DockItemModel item)
    {
        var menu = new ContextMenu
        {
            Style = (Style)Application.Current.Resources["GlassContextMenuStyle"]
        };

        var itemStyle = (Style)Application.Current.Resources["GlassMenuItemStyle"];

        var openNew = new MenuItem { Header = "Open New Window", Style = itemStyle };
        openNew.Click += (_, _) =>
        {
            _animationController.TriggerBounce(item);
            RunningAppsService.LaunchItem(item);
        };
        menu.Items.Add(openNew);

        var pinToggle = new MenuItem
        {
            Header = item.IsPinned ? "Unpin from Dock" : "Pin to Dock",
            Style = itemStyle
        };
        pinToggle.Click += async (_, _) =>
        {
            try
            {
                if (item.IsPinned)
                {
                    await UnpinItemAsync(item);
                }
                else
                {
                    await PinRunningItemAsync(item);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to toggle pin state.", ex);
            }
        };
        menu.Items.Add(pinToggle);

        if (item.IsRunning)
        {
            var closeWin = new MenuItem { Header = "Close Window", Style = itemStyle };
            closeWin.Click += (_, _) => RunningAppsService.CloseActiveWindow(item);
            menu.Items.Add(closeWin);

            var quit = new MenuItem { Header = "Quit", Style = itemStyle };
            quit.Click += (_, _) => RunningAppsService.QuitApplication(item);
            menu.Items.Add(quit);
        }

        return menu;
    }

    private void OnDockItemDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(InternalDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private async void OnDockItemDrop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(InternalDragFormat)
                && e.Data.GetData(InternalDragFormat) is DockItemModel source
                && sender is FrameworkElement { DataContext: DockItemModel target }
                && source.IsPinned && target.IsPinned && !ReferenceEquals(source, target))
            {
                int oldIdx = PinnedItems.IndexOf(source);
                int newIdx = PinnedItems.IndexOf(target);
                if (oldIdx >= 0 && newIdx >= 0)
                {
                    PinnedItems.Move(oldIdx, newIdx);
                    SyncPinnedConfigOrder();
                    await _configService.SaveAsync(_config);
                    _animationController.RefreshSlotCenters(DockContentPanel);
                }
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                await HandleExternalFileDropAsync(e);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed handling dock item drop.", ex);
        }
    }

    private void OnDockPillDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(InternalDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private async void OnDockPillDrop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                await HandleExternalFileDropAsync(e);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed handling external drop onto dock.", ex);
        }
    }

    private async Task HandleExternalFileDropAsync(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        bool changed = false;
        foreach (string rawPath in files)
        {
            string ext = Path.GetExtension(rawPath);
            if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                && !Directory.Exists(rawPath))
            {
                continue;
            }

            if (PinnedItems.Any(p => p.TargetPath.Equals(rawPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string name = Path.GetFileNameWithoutExtension(rawPath);
            if (string.IsNullOrWhiteSpace(name)) name = rawPath;

            var pinnedCfg = new PinnedAppConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                TargetPath = rawPath
            };

            var model = new DockItemModel
            {
                Id = pinnedCfg.Id,
                Kind = DockItemKind.PinnedApp,
                IsPinned = true,
                Name = name,
                TargetPath = rawPath
            };

            _config.PinnedApps.Add(pinnedCfg);
            PinnedItems.Add(model);
            changed = true;

            _ = LoadSingleItemIconAsync(model);
        }

        if (changed)
        {
            await _configService.SaveAsync(_config);
            _runningAppsService.RefreshNow();
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnRunningAppsChanged(object? sender, IReadOnlyList<RunningAppGroup> runningGroups)
    {
        if (_isClosing) return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ReconcileRunningApps(runningGroups));
            return;
        }

        ReconcileRunningApps(runningGroups);
    }

    private void ReconcileRunningApps(IReadOnlyList<RunningAppGroup> runningGroups)
    {
        if (_isClosing) return;

        var matchedGroupKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Update running state & window handles for pinned apps
        foreach (var pinned in PinnedItems)
        {
            var match = runningGroups.FirstOrDefault(g => MatchesPinnedApp(pinned, g));
            if (match is not null)
            {
                matchedGroupKeys.Add(match.GroupKey);
                pinned.IsRunning = true;
                pinned.ProcessId = match.PrimaryProcessId;
                pinned.ProcessName = match.ProcessName;
                pinned.ActiveWindowHandle = match.ActiveWindowHandle;
                pinned.WindowHandles.Clear();
                pinned.WindowHandles.AddRange(match.WindowHandles);
            }
            else
            {
                pinned.IsRunning = false;
                pinned.ProcessId = 0;
                pinned.ActiveWindowHandle = IntPtr.Zero;
                pinned.WindowHandles.Clear();
            }
        }

        // 2. Sync unpinned running apps into RunningItems (preserving order & cached icons)
        var unpinnedGroups = runningGroups.Where(g => !matchedGroupKeys.Contains(g.GroupKey)).ToList();
        var activeKeys = new HashSet<string>(unpinnedGroups.Select(g => g.GroupKey), StringComparer.OrdinalIgnoreCase);

        for (int i = RunningItems.Count - 1; i >= 0; i--)
        {
            if (!activeKeys.Contains(RunningItems[i].Id))
            {
                RunningItems.RemoveAt(i);
            }
        }

        foreach (var group in unpinnedGroups)
        {
            var existing = RunningItems.FirstOrDefault(r => r.Id.Equals(group.GroupKey, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.IsRunning = true;
                existing.ProcessId = group.PrimaryProcessId;
                existing.ProcessName = group.ProcessName;
                existing.ActiveWindowHandle = group.ActiveWindowHandle;
                existing.WindowHandles.Clear();
                existing.WindowHandles.AddRange(group.WindowHandles);
            }
            else
            {
                var model = new DockItemModel
                {
                    Id = group.GroupKey,
                    Kind = DockItemKind.RunningApp,
                    IsPinned = false,
                    IsRunning = true,
                    Name = group.DisplayName,
                    TargetPath = group.ExecutablePath,
                    ProcessId = group.PrimaryProcessId,
                    ProcessName = group.ProcessName,
                    ActiveWindowHandle = group.ActiveWindowHandle
                };
                model.WindowHandles.AddRange(group.WindowHandles);

                RunningItems.Add(model);
                _ = LoadSingleItemIconAsync(model);
            }
        }
    }

    private static bool MatchesPinnedApp(DockItemModel pinned, RunningAppGroup running)
    {
        string pinnedPath = Environment.ExpandEnvironmentVariables(pinned.TargetPath ?? string.Empty);

        if (!string.IsNullOrWhiteSpace(running.ExecutablePath)
            && !string.IsNullOrWhiteSpace(pinnedPath)
            && running.ExecutablePath.Equals(pinnedPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string pinnedExe = Path.GetFileNameWithoutExtension(pinnedPath);
        if (!string.IsNullOrWhiteSpace(pinnedExe)
            && running.ProcessName.Equals(pinnedExe, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Common Windows alias mappings (wt -> WindowsTerminal, calc -> CalculatorApp, Settings UWP -> SystemSettings)
        if (pinnedExe.Equals("wt", StringComparison.OrdinalIgnoreCase)
            && running.ProcessName.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (pinnedExe.Equals("calc", StringComparison.OrdinalIgnoreCase)
            && running.ProcessName.Equals("CalculatorApp", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (pinned.IsUwp
            && pinnedPath.Contains("immersivecontrolpanel", StringComparison.OrdinalIgnoreCase)
            && running.ProcessName.Equals("SystemSettings", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private async Task PinRunningItemAsync(DockItemModel runningItem)
    {
        if (string.IsNullOrWhiteSpace(runningItem.TargetPath)) return;

        var cfg = new PinnedAppConfig
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = runningItem.Name,
            TargetPath = runningItem.TargetPath
        };
        _config.PinnedApps.Add(cfg);

        RunningItems.Remove(runningItem);

        var pinnedModel = new DockItemModel
        {
            Id = cfg.Id,
            Kind = DockItemKind.PinnedApp,
            IsPinned = true,
            IsRunning = runningItem.IsRunning,
            Name = runningItem.Name,
            TargetPath = runningItem.TargetPath,
            Icon = runningItem.Icon,
            ProcessId = runningItem.ProcessId,
            ProcessName = runningItem.ProcessName,
            ActiveWindowHandle = runningItem.ActiveWindowHandle
        };
        pinnedModel.WindowHandles.AddRange(runningItem.WindowHandles);

        PinnedItems.Add(pinnedModel);
        await _configService.SaveAsync(_config);
    }

    private async Task UnpinItemAsync(DockItemModel pinnedItem)
    {
        PinnedItems.Remove(pinnedItem);
        _config.PinnedApps.RemoveAll(c => c.Id == pinnedItem.Id);
        await _configService.SaveAsync(_config);
        _runningAppsService.RefreshNow();
    }

    private void SyncPinnedConfigOrder()
    {
        var byId = _config.PinnedApps.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var reordered = new List<PinnedAppConfig>(PinnedItems.Count);
        foreach (var item in PinnedItems)
        {
            if (byId.TryGetValue(item.Id, out var cfg))
            {
                reordered.Add(cfg);
            }
        }
        _config.PinnedApps = reordered;
    }

    private async Task LoadSingleItemIconAsync(DockItemModel item)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            int extractPx = Math.Max(96, (int)Math.Ceiling(IconSize * 1.6 * Math.Max(dpi.DpiScaleX, dpi.DpiScaleY)));
            string src = !string.IsNullOrWhiteSpace(item.IconPath) ? item.IconPath : item.TargetPath;
            var icon = await _iconCacheService.GetIconAsync(src, item.Name, extractPx);
            if (!_isClosing)
            {
                await Dispatcher.InvokeAsync(() => item.Icon = icon);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed loading icon for '{item.Name}'.", ex);
        }
    }

    private static Image? FindDescendantImage(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Image img) return img;
            var nested = FindDescendantImage(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private CustomPopupPlacement[] CenterToolTipAboveIcon(
        Size popupSize,
        Size targetSize,
        Point offset)
    {
        double extraLift = Math.Max(0.0, (_config.Appearance.MagnificationScale - 1.0) * IconSize) + 8.0;
        double x = (targetSize.Width - popupSize.Width) / 2.0;
        double y = -popupSize.Height - extraLift;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    private async void OnToggleReducedTransparencyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _config.Appearance.ReducedTransparency = !_config.Appearance.ReducedTransparency;
            _themeService.UpdateFromConfig(_config.Appearance);
            await _configService.SaveAsync(_config);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to toggle Reduced Transparency setting.", ex);
        }
    }

    private void OnOpenConfigFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Logger.AppDataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = Logger.AppDataDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to open config folder.", ex);
        }
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnDockClosed(object? sender, EventArgs e)
    {
        _isClosing = true;

        CloseActiveWidgetPopup();
        _widgetManager.Dispose();

        _autoHideController.HiddenStateChanged -= OnAutoHideStateChanged;
        _autoHideController.Dispose();
        _appBarHelper.Dispose();
        TaskbarHelper.RestoreAllTaskbars();

        _runningAppsService.RunningAppsChanged -= OnRunningAppsChanged;
        _runningAppsService.Dispose();
        _animationController.Dispose();
        _themeService.ThemeChanged -= OnThemeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        if (_hwndSource is not null)
        {
            if (_hotkeyRegistered)
            {
                NativeMethods.UnregisterHotKey(_hwndSource.Handle, QuickLauncherHotkeyId);
                _hotkeyRegistered = false;
            }
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        if (_quickLauncher is not null && _quickLauncher.IsLoaded)
        {
            _quickLauncher.Close();
        }

        if (_settingsWindow is not null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Close();
        }

        if (_backdropWindow.IsLoaded)
        {
            _backdropWindow.Close();
        }
    }
}
