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
    private const int QuickLauncherHotkeyId = 0x4744;
    private const int SettingsHotkeyId = 0x4745;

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
    private readonly DesktopBackdropCaptureService _liquidCaptureService;
    private readonly SuspendMonitorService _suspendMonitor;
    private readonly GenieWindowEffectService? _genieEffectService;
    private bool _genieHooksAttached;
    private bool _isSuspended;
    private readonly uint _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");
    private readonly int _monitorIndex;
    private readonly bool _isPrimaryInstance;

    private readonly Dictionary<DockItemModel, FrameworkElement> _itemSlotElements = [];
    private readonly HashSet<DockItemModel> _shrinkingOutItems = [];

    private HwndSource? _hwndSource;
    private WidgetPopupWindow? _activeWidgetPopup;
    private QuickLauncherWindow? _quickLauncher;
    private bool _launcherHotkeyRegistered;
    private bool _settingsHotkeyRegistered;
    private bool _isClosing;
    private bool _isSyncingPosition;
    private bool _isAutoHidden;
    private bool _isFullscreenHidden;
    private bool _isContextMenuOpen;
    private double _effectiveEdgeMarginDip = 12.0;

    public ObservableCollection<DockItemModel> PinnedItems { get; } = [];
    public ObservableCollection<DockItemModel> RunningItems { get; } = [];
    public ObservableCollection<DockWidgetSlot> WidgetSlots { get; } = [];
    public ObservableCollection<DockItemModel> SystemItems { get; } = [];
    public ObservableCollection<TrayIconItem> TrayBarItems { get; } = [];

    public IReadOnlyList<WidgetDescriptor> AvailableWidgets => _widgetManager.AvailableWidgets;

    public static readonly DependencyProperty IconSizeProperty =
        DependencyProperty.Register(nameof(IconSize), typeof(double), typeof(DockWindow), new PropertyMetadata(48.0));

    public static readonly DependencyProperty IconSlotMarginProperty =
        DependencyProperty.Register(nameof(IconSlotMargin), typeof(Thickness), typeof(DockWindow), new PropertyMetadata(new Thickness(3, 0, 3, 0)));

    public static readonly DependencyProperty IconHostBottomMarginProperty =
        DependencyProperty.Register(nameof(IconHostBottomMargin), typeof(Thickness), typeof(DockWindow), new PropertyMetadata(new Thickness(0, 0, 0, 8)));

    public static readonly DependencyProperty DockOrientationProperty =
        DependencyProperty.Register(nameof(DockOrientation), typeof(Orientation), typeof(DockWindow), new PropertyMetadata(Orientation.Horizontal));

    public static readonly DependencyProperty UseUniformIconPlatesProperty =
        DependencyProperty.Register(nameof(UseUniformIconPlates), typeof(bool), typeof(DockWindow), new PropertyMetadata(true));

    public static readonly DependencyProperty ShowRunningDotsProperty =
        DependencyProperty.Register(nameof(ShowRunningDots), typeof(bool), typeof(DockWindow), new PropertyMetadata(true));

    public static readonly DependencyProperty ShowLabelsProperty =
        DependencyProperty.Register(nameof(ShowLabels), typeof(bool), typeof(DockWindow), new PropertyMetadata(true));

    public double IconSize { get => (double)GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }
    public Thickness IconSlotMargin { get => (Thickness)GetValue(IconSlotMarginProperty); set => SetValue(IconSlotMarginProperty, value); }
    public Thickness IconHostBottomMargin { get => (Thickness)GetValue(IconHostBottomMarginProperty); set => SetValue(IconHostBottomMarginProperty, value); }
    public Orientation DockOrientation { get => (Orientation)GetValue(DockOrientationProperty); set => SetValue(DockOrientationProperty, value); }
    public bool UseUniformIconPlates { get => (bool)GetValue(UseUniformIconPlatesProperty); set => SetValue(UseUniformIconPlatesProperty, value); }
    public bool ShowRunningDots { get => (bool)GetValue(ShowRunningDotsProperty); set => SetValue(ShowRunningDotsProperty, value); }
    public bool ShowLabels { get => (bool)GetValue(ShowLabelsProperty); set => SetValue(ShowLabelsProperty, value); }

    private bool HasActiveWidgetPopup { get; set; }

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

        _liquidCaptureService = new DesktopBackdropCaptureService(this, GetDockPillCaptureRectPx);
        _liquidCaptureService.FrameUpdated += OnLiquidBackdropFrameUpdated;
        _liquidCaptureService.CaptureFailed += OnLiquidBackdropFailed;

        _suspendMonitor = new SuspendMonitorService(Dispatcher);
        _suspendMonitor.SuspendedChanged += OnSuspendStateChanged;

        if (_isPrimaryInstance)
        {
            _genieEffectService = new GenieWindowEffectService(Dispatcher);
        }

        InitializeComponent();

        ApplyAppearanceProperties();
        ApplyDockOrientation();
#if DEBUG
        StyleGalleryMenuItem.Visibility = Visibility.Visible;
#endif

        PinnedAppsItemsControl.ItemsSource = PinnedItems;
        RunningAppsItemsControl.ItemsSource = RunningItems;
        WidgetsItemsControl.ItemsSource = WidgetSlots;
        SystemItemsControl.ItemsSource = SystemItems;
        TrayBarItemsControl.ItemsSource = TrayBarItems;

        RegisterWidgets();

        Loaded += OnLoaded;
        SizeChanged += OnDockSizeChanged;
        Closed += OnDockClosed;

        _themeService.ThemeChanged += OnThemeChanged;
        _runningAppsService.RunningAppsChanged += OnRunningAppsChanged;
        _runningAppsService.ShellHostForegroundChanged += OnShellHostForegroundChanged;
        _autoHideController.HiddenStateChanged += OnAutoHideStateChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowBackdropHelper.ApplyDockWindowStyles(this, clickThrough: false);

        _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
        _hwndSource?.AddHook(WndProc);

        if (_isPrimaryInstance && _hwndSource is not null)
        {
            _launcherHotkeyRegistered = NativeMethods.RegisterHotKey(
                _hwndSource.Handle,
                QuickLauncherHotkeyId,
                NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
                NativeMethods.VK_SPACE);

            if (!_launcherHotkeyRegistered) Logger.Warn("Alt+Space unavailable. Use the dock menu for Quick Launcher.");
            RegisterSettingsHotkey();
        }

        if (_hwndSource is not null)
        {
            _suspendMonitor.Start(_hwndSource.Handle);
        }
    }

    public void RegisterSettingsHotkey()
    {
        if (!_isPrimaryInstance || _hwndSource is null) return;

        if (_settingsHotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, SettingsHotkeyId);
            _settingsHotkeyRegistered = false;
        }

        if (TryParseHotkey(_config.Behavior.SettingsHotkey, out uint mods, out uint vk))
        {
            _settingsHotkeyRegistered = NativeMethods.RegisterHotKey(
                _hwndSource.Handle,
                SettingsHotkeyId,
                mods | NativeMethods.MOD_NOREPEAT,
                vk);

            if (!_settingsHotkeyRegistered)
            {
                Logger.Warn($"Could not register Settings hotkey '{_config.Behavior.SettingsHotkey}'.");
            }
        }
    }

    private static bool TryParseHotkey(string? text, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        foreach (string raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || raw.Equals("Control", StringComparison.OrdinalIgnoreCase))
                modifiers |= 0x0002; // MOD_CONTROL
            else if (raw.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                modifiers |= 0x0001; // MOD_ALT
            else if (raw.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                modifiers |= 0x0004; // MOD_SHIFT
            else if (raw.Equals("Win", StringComparison.OrdinalIgnoreCase))
                modifiers |= 0x0008; // MOD_WIN
            else if (Enum.TryParse<Key>(raw, ignoreCase: true, out var key))
                vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        }

        return modifiers != 0 && vk != 0;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            PopulateStaticItems();
            SyncWidgetsFromConfig();
            ApplyTheme(_themeService.CurrentPalette);

            await Dispatcher.InvokeAsync(PositionDockAndSyncBackdrop, System.Windows.Threading.DispatcherPriority.Loaded);
            await LoadAllIconsAsync();

            ApplyBehaviorSettings();
            _runningAppsService.Start();
            TrimWorkingSetOnce();

            // Gentle delayed trim after JIT/PGO warmup so steady-state working set stays well under 100 MB
            _ = Task.Delay(6000).ContinueWith(_ =>
            {
                if (!_isClosing) TrimWorkingSetOnce();
            });
        }
        catch (Exception ex)
        {
            Logger.Error("Error during DockWindow initialization.", ex);
        }
    }

    private void ApplyAppearanceProperties()
    {
        double targetIconSize = _config.Appearance.IconSize;
        double targetEdgeMargin = _config.Appearance.ScreenEdgeMargin;
        Thickness pillPad = new(10, 8, 10, 6);
        Thickness hostBottomMargin = new(0, 0, 0, 8);
        double cornerRadius = _config.Appearance.CornerRadius;

        // Auto-fit icon size & spacing inside reserved space when enabled (Match taskbar or Custom)
        if (_config.Behavior.AutoFitIconSize
            && _config.Behavior.ReservedSpaceMode is ReservedSpaceMode.MatchWindowsTaskbar or ReservedSpaceMode.Custom)
        {
            double reservedDip = GetTargetReservedThicknessDip();
            var fit = TaskbarHelper.ComputeAutoFitMetrics(reservedDip, _config.Appearance.ScreenEdgeMargin);
            targetIconSize = fit.IconSizeDip;
            targetEdgeMargin = fit.EdgeMarginDip;
            pillPad = new Thickness(fit.PillPadHorizontalDip, fit.PillPadTopDip, fit.PillPadHorizontalDip, fit.PillPadBottomDip);
            hostBottomMargin = new Thickness(0, 0, 0, fit.DotStripMarginDip);

            double estPillThickness = targetIconSize + fit.DotStripMarginDip + fit.PillPadTopDip + fit.PillPadBottomDip;
            cornerRadius = Math.Min(cornerRadius, Math.Max(10.0, Math.Floor(estPillThickness * 0.5)));
        }

        IconSize = targetIconSize;
        _effectiveEdgeMarginDip = targetEdgeMargin;
        IconHostBottomMargin = hostBottomMargin;
        DockPillBorder.Padding = pillPad;

        UseUniformIconPlates = _config.Appearance.UniformIconPlates;
        ShowRunningDots = _config.Behavior.ShowRunningDots;
        ShowLabels = _config.Behavior.ShowLabels;

        double halfGap = _config.Appearance.IconSpacing / 2.0;
        bool isVertical = _config.Behavior.Position is DockPosition.Left or DockPosition.Right;
        IconSlotMargin = isVertical ? new Thickness(0, halfGap, 0, halfGap) : new Thickness(halfGap, 0, halfGap, 0);

        _animationController.Configure(targetIconSize, _config.Appearance.MagnificationScale,
            _config.Appearance.IconSpacing, _config.Behavior.Position);
        DockPillBorder.CornerRadius = new CornerRadius(cornerRadius);
    }

    private double GetTargetReservedThicknessDip()
    {
        if (_config.Behavior.ReservedSpaceMode == ReservedSpaceMode.Custom)
        {
            return Math.Clamp(_config.Behavior.CustomReservedSpaceDips, 32.0, 120.0);
        }

        var mon = GetAssignedMonitorDescriptor();
        int px = TaskbarHelper.ResolveNativeTaskbarThicknessPx(mon, _config.Behavior.MonitorTaskbarMetrics);
        double dpiScale = mon.DpiScale > 0.5 ? mon.DpiScale : 1.0;
        return px / dpiScale;
    }

    private void PopulateStaticItems()
    {
        // Build pinned items strictly from visible config entries in exact user order
        var existingById = PinnedItems.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        PinnedItems.Clear();

        foreach (var app in _config.PinnedApps)
        {
            if (!app.Visible) continue;

            bool missing = !RunningAppsService.ValidateTargetExists(app.Type, app.TargetPath);
            existingById.TryGetValue(app.Id, out var prev);

            var model = new DockItemModel
            {
                Id = app.Id,
                Kind = DockItemKind.PinnedApp,
                ItemType = app.Type,
                IsPinned = true,
                Name = app.Name,
                TargetPath = app.TargetPath,
                Arguments = app.Arguments,
                WorkingDirectory = app.WorkingDirectory,
                IconPath = app.IconPath,
                CustomIcon = app.CustomIcon,
                RunAsAdmin = app.RunAsAdmin,
                OpenNewInstance = app.OpenNewInstance,
                IsUwp = app.IsUwp || app.Type == DockItemType.StoreApp,
                IsTargetMissing = missing,
                Icon = prev?.Icon
            };

            PinnedItems.Add(model);
        }

        if (SystemItems.Count == 0)
        {
            string downloadsPath = NativeMethods.DownloadsPath;

            SystemItems.Add(new DockItemModel
            {
                Id = "system-downloads",
                Kind = DockItemKind.SystemStack,
                ItemType = DockItemType.Folder,
                Name = "Downloads",
                TargetPath = downloadsPath
            });

            SystemItems.Add(new DockItemModel
            {
                Id = "system-recycle-bin",
                Kind = DockItemKind.SystemStack,
                ItemType = DockItemType.ShellTarget,
                Name = "Recycle Bin",
                TargetPath = "shell:RecycleBinFolder"
            });
        }
    }

    private async Task LoadAllIconsAsync()
    {
        var allItems = PinnedItems.Concat(SystemItems).ToList();
        var dpi = VisualTreeHelper.GetDpi(this);
        int extractPx = Math.Max(96, (int)Math.Ceiling(IconSize * 1.6 * Math.Max(dpi.DpiScaleX, dpi.DpiScaleY)));

        var tasks = allItems.Select(async item =>
        {
            var icon = await _iconCacheService.GetItemIconAsync(
                item.ItemType,
                item.TargetPath,
                item.IconPath,
                item.CustomIcon,
                item.Name,
                extractPx);

            if (!_isClosing)
            {
                await Dispatcher.InvokeAsync(() => item.Icon = icon);
            }
        });

        await Task.WhenAll(tasks);
    }

    private void OnThemeChanged(object? sender, DockThemePalette palette)
    {
        if (Dispatcher.CheckAccess()) ApplyTheme(palette);
        else Dispatcher.BeginInvoke(() => ApplyTheme(palette));
    }

    private void ApplyTheme(DockThemePalette palette)
    {
        if (_isClosing) return;

        // Liquid Glass is the only style; disable legacy Acrylic backdrop window
        _backdropWindow.SetAcrylicEnabled(false, palette.AcrylicTintColor);
        _liquidCaptureService.SetPerformanceMode(_config.Appearance.Performance);

        if (_isSuspended)
        {
            _liquidCaptureService.Stop();
            return;
        }

        string? systemFallback = GlassWindowHelper.GetAutomaticFallbackReason(_config.Appearance);
        if (systemFallback is null && !_isAutoHidden)
        {
            if (DockPillBorder.IsLiquidGlassActive && _liquidCaptureService.IsRunning)
            {
                DockPillBorder.UpdateLiquidParams(_config.Appearance, palette.IsDarkMode);
                DockPillBorder.TintOverrideBrush = null;
                return;
            }

            bool shaderOk = DockPillBorder.EnableLiquidGlass(_config.Appearance, palette.IsDarkMode);

            if (shaderOk && _liquidCaptureService.TryStart())
            {
                GlassWindowHelper.RecordRuntimeFallback(null);
                DockPillBorder.TintOverrideBrush = null;
                return;
            }

            GlassWindowHelper.RecordRuntimeFallback(shaderOk
                ? "Desktop backdrop capture unavailable"
                : "Liquid Glass shader initialization failed");
        }
        else if (systemFallback is not null)
        {
            GlassWindowHelper.RecordRuntimeFallback(systemFallback);
        }

        // Internal automatic fallback: clean clear tinted glass fill
        _liquidCaptureService.Stop();
        DockPillBorder.DisableLiquidGlass();
        var fallbackPalette = ThemeService.BuildPalette(_config.Appearance, forceQuality: GlassQuality.Low);
        DockPillBorder.TintOverrideBrush = fallbackPalette.GlassTintBrush;
    }

    private NativeMethods.RECT? GetDockPillCaptureRectPx()
    {
        if (_isClosing || !IsLoaded || _isAutoHidden || DockPillBorder.ActualWidth <= 0 || DockPillBorder.ActualHeight <= 0)
        {
            return null;
        }

        var rect = GetDockPillScreenRectPx();
        return rect.Width > 0 && rect.Height > 0 ? rect : null;
    }

    private void OnLiquidBackdropFrameUpdated(LiquidBackdropFrame frame)
    {
        if (_isClosing || _isAutoHidden) return;
        DockPillBorder.UpdateLiquidBackdrop(
            frame,
            _config.Appearance,
            _themeService.CurrentPalette.IsDarkMode);
    }

    private void OnLiquidBackdropFailed(string reason)
    {
        if (_isClosing) return;
        GlassWindowHelper.RecordRuntimeFallback(reason);
        DockPillBorder.DisableLiquidGlass();
        var fallback = ThemeService.BuildPalette(_config.Appearance, forceQuality: GlassQuality.Low);
        DockPillBorder.TintOverrideBrush = fallback.GlassTintBrush;
    }

    private void OnDockSizeChanged(object sender, SizeChangedEventArgs e)
    {
        PositionDockAndSyncBackdrop();
        if (_config.Behavior.ReserveScreenSpace) UpdateAppBarReservation();
        _animationController.RefreshSlotCenters(DockContentPanel);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_isPrimaryInstance)
            {
                if (TaskbarHelper.CaptureAndPersistTaskbarMetrics(_config))
                {
                    (Application.Current as App)?.SettingsService?.ScheduleDebouncedSave();
                }
                TaskbarHelper.ReapplyIfHidden();
            }
            ApplyAppearanceProperties();
            PositionDockAndSyncBackdrop();
            UpdateAppBarReservation();
        });

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_isPrimaryInstance)
        {
            if (TaskbarHelper.CaptureAndPersistTaskbarMetrics(_config))
            {
                (Application.Current as App)?.SettingsService?.ScheduleDebouncedSave();
            }
            TaskbarHelper.ReapplyIfHidden();
        }
        ApplyAppearanceProperties();
        PositionDockAndSyncBackdrop();
        UpdateAppBarReservation();
    }

    private void PositionDockAndSyncBackdrop()
    {
        if (_isClosing || !IsLoaded || ActualWidth <= 0 || ActualHeight <= 0) return;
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

            double edgeMarginDip = _effectiveEdgeMarginDip;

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

            double windowLeftDip = Math.Round((pillLeftDip - SideMarginDip) * dpiX) / dpiX;
            double windowTopDip = Math.Round((pillTopDip - TopHeadroomDip) * dpiY) / dpiY;

            if (Math.Abs(Left - windowLeftDip) > 0.25) Left = windowLeftDip;
            if (Math.Abs(Top - windowTopDip) > 0.25) Top = windowTopDip;

            SyncBackdropToPill();
        }
        finally
        {
            _isSyncingPosition = false;
        }
    }

    private void SyncBackdropToPill()
    {
        if (_isClosing || !IsLoaded || _isAutoHidden || !_backdropWindow.IsAcrylicActive) return;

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
        if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            if (_isPrimaryInstance) TaskbarHelper.ReapplyIfHidden();
            Dispatcher.BeginInvoke(() =>
            {
                UpdateAppBarReservation();
                if (_config.Behavior.ShowTrayButton) _ = RefreshTrayBarIconsAsync();
            });
        }
        else if (msg == NativeMethods.WM_WINDOWPOSCHANGED && !_isSyncingPosition && _backdropWindow.IsAcrylicActive && !_isAutoHidden)
        {
            SyncBackdropToPill();
        }
        else if (msg == _appBarHelper.CallbackMessageId && wParam.ToInt32() == NativeMethods.ABN_POSCHANGED)
        {
            Dispatcher.BeginInvoke(UpdateAppBarReservation);
        }
        else if (msg == NativeMethods.WM_POWERBROADCAST)
        {
            _suspendMonitor.HandlePowerBroadcast(wParam, lParam);
        }
        else if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == QuickLauncherHotkeyId)
            {
                handled = true;
                Dispatcher.BeginInvoke(ToggleQuickLauncher);
            }
            else if (id == SettingsHotkeyId)
            {
                handled = true;
                Dispatcher.BeginInvoke(() => OpenSettingsWindow());
            }
        }

        return IntPtr.Zero;
    }

    public void ApplyBehaviorSettings()
    {
        if (_isClosing) return;

        if (_isPrimaryInstance)
        {
            TaskbarHelper.SetTaskbarHidden(_config.Behavior.HideWindowsTaskbar);
            SyncGenieEffectHooks(_config.Behavior.ExperimentalGenieEffect);
            RegisterSettingsHotkey();
        }

        if (_config.Behavior.ReserveScreenSpace && _config.Behavior.AutoHide)
        {
            _config.Behavior.AutoHide = false;
        }

        SearchButtonSlot.Visibility = _config.Behavior.ShowSearchButton ? Visibility.Visible : Visibility.Collapsed;
        TaskViewButtonSlot.Visibility = _config.Behavior.ShowTaskViewButton ? Visibility.Visible : Visibility.Collapsed;
        NotificationCenterSlot.Visibility = _config.Behavior.ShowNotificationCenterButton ? Visibility.Visible : Visibility.Collapsed;
        TrayButtonSlot.Visibility = _config.Behavior.ShowTrayButton ? Visibility.Visible : Visibility.Collapsed;
        TrayBarItemsControl.Visibility = _config.Behavior.ShowTrayButton && TrayBarItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_config.Behavior.ShowTrayButton)
        {
            _ = RefreshTrayBarIconsAsync();
        }
        else if (TrayBarItems.Count > 0)
        {
            TrayBarItems.Clear();
        }

        ApplyAppearanceProperties();
        ApplyDockOrientation();
        UpdateAppBarReservation();
        _autoHideController.SetEnabled(_config.Behavior.AutoHide, _config.Behavior.AutoHideDelaySeconds);
        PositionDockAndSyncBackdrop();
    }

    public void ReloadFromConfig(bool reloadItems = true, bool reloadWidgets = true)
    {
        if (_isClosing) return;

        ApplyAppearanceProperties();
        if (reloadItems)
        {
            PopulateStaticItems();
            _ = LoadAllIconsAsync();
        }
        if (reloadWidgets)
        {
            SyncWidgetsFromConfig();
        }

        ApplyBehaviorSettings();
        _runningAppsService.RefreshNow();
    }

    public void RefreshRunningApps()
    {
        if (_isClosing) return;
        _runningAppsService.RefreshNow(forceNotify: false);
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
            RunningAppsSeparator.Width = 34;
            RunningAppsSeparator.Height = 1;
            RunningAppsSeparator.Margin = new Thickness(0, 6, 0, 6);
        }
        else
        {
            DockSeparatorBorder.Width = 1;
            DockSeparatorBorder.Height = 38;
            DockSeparatorBorder.Margin = new Thickness(6, 0, 6, 6);
            RunningAppsSeparator.Width = 1;
            RunningAppsSeparator.Height = 34;
            RunningAppsSeparator.Margin = new Thickness(6, 0, 6, 6);
        }
    }

    private MonitorDescriptor GetAssignedMonitorDescriptor()
    {
        var monitors = MonitorHelper.GetAllMonitors();
        if (_monitorIndex >= 0 && _monitorIndex < monitors.Count)
        {
            return monitors[_monitorIndex];
        }

        return monitors[0];
    }

    private (NativeMethods.RECT WorkAreaPx, NativeMethods.RECT MonitorBoundsPx) GetAssignedMonitorRects()
    {
        var m = GetAssignedMonitorDescriptor();
        return (m.WorkAreaPx, m.MonitorBoundsPx);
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

        var mon = GetAssignedMonitorDescriptor();
        var dpi = VisualTreeHelper.GetDpi(this);
        bool vertical = _config.Behavior.Position != DockPosition.Bottom;
        double axisDpi = vertical
            ? (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : mon.DpiScale)
            : (dpi.DpiScaleY > 0 ? dpi.DpiScaleY : mon.DpiScale);

        int thicknessPx;
        switch (_config.Behavior.ReservedSpaceMode)
        {
            case ReservedSpaceMode.MatchWindowsTaskbar:
                thicknessPx = TaskbarHelper.ResolveNativeTaskbarThicknessPx(mon, _config.Behavior.MonitorTaskbarMetrics);
                break;

            case ReservedSpaceMode.Custom:
                thicknessPx = (int)Math.Round(Math.Clamp(_config.Behavior.CustomReservedSpaceDips, 32.0, 120.0) * axisDpi);
                break;

            default: // FitDock
                double thickness = vertical ? DockPillBorder.ActualWidth : DockPillBorder.ActualHeight;
                double pillThicknessDip = (thickness > 0 ? thickness : IconSize + 16.0) + _effectiveEdgeMarginDip;
                thicknessPx = (int)Math.Round(pillThicknessDip * axisDpi);
                break;
        }

        _appBarHelper.RegisterOrUpdate(hwnd, _config.Behavior.Position, mon.MonitorBoundsPx, thicknessPx);
    }

    private NativeMethods.RECT GetDockPillScreenRectPx()
    {
        if (!IsLoaded || DockPillBorder.ActualWidth <= 0 || DockPillBorder.ActualHeight <= 0) return default;

        var dpi = VisualTreeHelper.GetDpi(this);
        Point topLeft = DockPillBorder.PointToScreen(new Point(-DockSlideTransform.X, -DockSlideTransform.Y));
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
            DockPillBorder.ClearSpecularPointer();
            _liquidCaptureService.Stop();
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

            if (!hide) ApplyTheme(_themeService.CurrentPalette);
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
            if (!hide) ApplyTheme(_themeService.CurrentPalette);
        };

        DockSlideTransform.BeginAnimation(targetProp, anim);
    }

    public void OpenSettingsWindow(string? editItemId = null)
    {
        if (_isClosing) return;
        (Application.Current as App)?.OpenSettingsWindow(editItemId);
    }

    private void OnDockContextMenuOpened(object sender, RoutedEventArgs e)
    {
        _isContextMenuOpen = true;
        ToggleHideTaskbarMenuItem.Header = _config.Behavior.HideWindowsTaskbar
            ? "Hide Windows Taskbar (On)"
            : "Hide Windows Taskbar (Off)";
    }

    private void OnDockContextMenuClosed(object sender, RoutedEventArgs e) => _isContextMenuOpen = false;

    private void OnToggleHideTaskbarClick(object sender, RoutedEventArgs e)
    {
        _config.Behavior.HideWindowsTaskbar = !_config.Behavior.HideWindowsTaskbar;
        (Application.Current as App)?.SettingsService?.NotifySettingChanged("Dock", saveNow: true);
        (Application.Current as App)?.RefreshAllDocksFromSettings("Dock");
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsWindow();
    private void OnOpenStyleGalleryClick(object sender, RoutedEventArgs e) => (Application.Current as App)?.OpenStyleGallery();
    private void OnExitClick(object sender, RoutedEventArgs e) => Application.Current.Shutdown(0);

    #region Taskbar Replacement Shell Buttons (Start, Search, Task View, Notification Center, Show Desktop)

    private void OnShellButtonLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Grid slot) return;
        if (slot.ToolTip is ToolTip tip) tip.CustomPopupPlacementCallback = CenterToolTipAboveIcon;
        if (slot.Children.Count > 0 && slot.Children[0] is UIElement host)
        {
            var (scale, translate) = AttachMutableTransforms(host);
            _animationController.RegisterSlot(slot, slot, scale, translate);
            _animationController.RefreshSlotCenters(DockContentPanel);
        }
    }

    private void OnShellButtonUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Grid slot) _animationController.UnregisterSlot(slot);
    }

    private bool _startMenuOpen;
    private bool _winSearchOpen;
    private bool _quickLauncherOpen;
    private bool _trayPopupOpen;

    private void OnShellHostForegroundChanged(bool startOpen, bool searchOpen)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            _startMenuOpen = startOpen;
            _winSearchOpen = searchOpen;
            StartSelectionPlate.Tag = _startMenuOpen;
            SearchSelectionPlate.Tag = _quickLauncherOpen || _winSearchOpen;
            SyncOverlaySelectionExclusivity();
        });
    }

    private void OnShellButtonPressDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Grid slot)
        {
            SetShellButtonPressed(slot, true);
            SnapSelectionPlateInstantOn(slot);
            PlayWhiteTapPulseOnElement(slot);
        }
    }

    private void OnShellButtonPressUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Grid slot) SetShellButtonPressed(slot, false);
    }

    private void OnShellButtonPressCancel(object sender, MouseEventArgs e)
    {
        if (sender is Grid slot) SetShellButtonPressed(slot, false);
    }

    private void SetShellButtonPressed(Grid slot, bool pressed)
    {
        if (ReferenceEquals(slot, StartButtonSlot)) StartSelectionPlate.Tag = pressed || _startMenuOpen;
        else if (ReferenceEquals(slot, SearchButtonSlot)) SearchSelectionPlate.Tag = pressed || _quickLauncherOpen || _winSearchOpen;
        else if (ReferenceEquals(slot, TaskViewButtonSlot)) TaskViewSelectionPlate.Tag = pressed;
        else if (ReferenceEquals(slot, NotificationCenterSlot)) NotifSelectionPlate.Tag = pressed;
        else if (ReferenceEquals(slot, TrayButtonSlot)) TraySelectionPlate.Tag = pressed || _trayPopupOpen;
        else if (ReferenceEquals(slot, ShowDesktopSlot)) DesktopSelectionPlate.Tag = pressed;
    }

    private void OnDockItemPressDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DockItemModel item } slot)
        {
            item.IsPressed = true;
            SnapSelectionPlateInstantOn(slot);
            PlayWhiteTapPulseOnElement(slot);
        }
    }

    private void OnDockItemPressUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DockItemModel item }) item.IsPressed = false;
    }

    private void OnDockItemPressCancel(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DockItemModel item }) item.IsPressed = false;
    }

    private void OnWidgetPressDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DockWidgetSlot slotModel } slotEl)
        {
            slotModel.IsPressed = true;
            SnapSelectionPlateInstantOn(slotEl);
            PlayWhiteTapPulseOnElement(slotEl);
        }
    }

    private static void SnapSelectionPlateInstantOn(DependencyObject slotRoot)
    {
        if (FindSelectionPlateBorder(slotRoot) is Border plate)
        {
            plate.BeginAnimation(OpacityProperty, null);
            plate.Opacity = 1.0;
        }
    }

    private static Border? FindSelectionPlateBorder(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Border b && b.Name.EndsWith("SelectionPlate", StringComparison.Ordinal)) return b;
            var nested = FindSelectionPlateBorder(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void OnWidgetPressUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DockWidgetSlot slotModel }) slotModel.IsPressed = false;
    }

    private void OnWidgetPressCancel(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DockWidgetSlot slotModel }) slotModel.IsPressed = false;
    }

    private void OnStartButtonClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _animationController.TriggerBounce(StartButtonSlot);
        TaskbarHelper.OpenStartMenu();
    }

    private void OnStartButtonKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space) { e.Handled = true; TaskbarHelper.OpenStartMenu(); }
    }

    private void OnSearchButtonClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        InvokeSearchAction();
    }

    private void OnSearchButtonKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space) { e.Handled = true; InvokeSearchAction(); }
    }

    private void InvokeSearchAction()
    {
        _animationController.TriggerBounce(SearchButtonSlot);
        ToggleQuickLauncher();
    }

    private void OnTaskViewButtonClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _animationController.TriggerBounce(TaskViewButtonSlot);
        TaskbarHelper.OpenTaskView();
    }

    private void OnTrayButtonClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenTrayIconsPopup(TrayButtonSlot);
    }

    private void OnTrayButtonKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space) { e.Handled = true; OpenTrayIconsPopup(TrayButtonSlot); }
    }

    private async Task RefreshTrayBarIconsAsync()
    {
        if (_isClosing || !_config.Behavior.ShowTrayButton) return;
        try
        {
            bool quickSettingsOn = _config.EnabledWidgets.Any(w => w.Equals("quicksettings", StringComparison.OrdinalIgnoreCase));
            var result = await SystemTrayEnumerationService.EnumerateAsync(_iconCacheService, includeSystemStatusIcons: !quickSettingsOn);
            if (!_isClosing)
            {
                await Dispatcher.InvokeAsync(() => ApplyTrayBarItems(result));
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Tray bar refresh failed: {ex.Message}");
        }
    }

    private void ApplyTrayBarItems(TrayEnumerationResult result)
    {
        if (_isClosing || !_config.Behavior.ShowTrayButton)
        {
            TrayBarItems.Clear();
            TrayBarItemsControl.Visibility = Visibility.Collapsed;
            return;
        }

        var prefs = _config.Behavior.TrayIconPreferences;
        var barIcons = result.Items
            .Where(it => SystemTrayEnumerationService.ResolveVisibility(it, prefs) == TrayIconVisibility.ShowInBar)
            .Take(8)
            .ToList();

        TrayBarItems.Clear();
        foreach (var icon in barIcons) TrayBarItems.Add(icon);
        TrayBarItemsControl.Visibility = TrayBarItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTrayBarItemLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement slot) return;
        if (slot.ToolTip is ToolTip tip) tip.CustomPopupPlacementCallback = CenterToolTipAboveIcon;
        if (slot.DataContext is not null && FindDescendantByName(slot, "TrayBarVisualHost") is UIElement host)
        {
            var (scale, translate) = AttachMutableTransforms(host);
            _animationController.RegisterSlot(slot.DataContext, slot, scale, translate);
            _animationController.RefreshSlotCenters(DockContentPanel);
        }
    }

    private void OnTrayBarItemUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: not null } slot) _animationController.UnregisterSlot(slot.DataContext);
    }

    private void OnTrayBarItemPressDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement slot)
        {
            if (FindSelectionPlateBorder(slot) is Border plate) plate.Tag = true;
            SnapSelectionPlateInstantOn(slot);
            PlayWhiteTapPulseOnElement(slot);
        }
    }

    private void OnTrayBarItemPressUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement slot && FindSelectionPlateBorder(slot) is Border plate) plate.Tag = false;
    }

    private void OnTrayBarItemPressCancel(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement slot && FindSelectionPlateBorder(slot) is Border plate) plate.Tag = false;
    }

    private void OnTrayBarItemLeftClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrayIconItem item })
        {
            e.Handled = true;
            _animationController.TriggerBounce(item);
            SystemTrayEnumerationService.ForwardLeftClick(item);
        }
    }

    private void OnTrayBarItemRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrayIconItem item })
        {
            e.Handled = true;
            SystemTrayEnumerationService.ForwardRightClick(item);
        }
    }

    private void OpenTrayIconsPopup(FrameworkElement anchor)
    {
        _animationController.TriggerBounce(TrayButtonSlot);
        if (_activeWidgetPopup is not null && _activeWidgetPopup.OwnerWidgetId == "system-tray")
        {
            CloseActiveWidgetPopup();
            return;
        }

        CloseActiveWidgetPopup();
        HasActiveWidgetPopup = true;
        _trayPopupOpen = true;
        TraySelectionPlate.Tag = true;
        SyncOverlaySelectionExclusivity();

        WidgetPopupWindow? popupRef = null;
        var view = TrayIconsPopupBuilder.CreateView(
            _config,
            _iconCacheService,
            () => popupRef?.SafeClose(),
            result => Dispatcher.BeginInvoke(() => ApplyTrayBarItems(result)));

        popupRef = new WidgetPopupWindow("system-tray", string.Empty, view, () =>
        {
            _trayPopupOpen = false;
            TraySelectionPlate.Tag = false;
            if (ReferenceEquals(_activeWidgetPopup, null) || _activeWidgetPopup.OwnerWidgetId == "system-tray")
            {
                _activeWidgetPopup = null;
                HasActiveWidgetPopup = false;
            }
            SyncOverlaySelectionExclusivity();
        });

        _activeWidgetPopup = popupRef;
        popupRef.ShowAnchoredTo(anchor, _config.Behavior.Position);
    }

    private void OnNotificationCenterClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _animationController.TriggerBounce(NotificationCenterSlot);
        TaskbarHelper.OpenNotificationCenter();
    }

    private void OnShowDesktopClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _animationController.TriggerBounce(ShowDesktopSlot);
        TaskbarHelper.ToggleShowDesktop();
    }

    private void OnShowDesktopKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space) { e.Handled = true; TaskbarHelper.ToggleShowDesktop(); }
    }

    #endregion

    private void OnDockItemLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement slot) return;

        if (slot.ToolTip is ToolTip tip)
        {
            tip.CustomPopupPlacementCallback = CenterToolTipAboveIcon;
        }

        if (slot.DataContext is DockItemModel item && FindDescendantByName(slot, "IconVisualHost") is UIElement host)
        {
            _itemSlotElements[item] = slot;
            var (scale, translate) = AttachMutableTransforms(host);

            TranslateTransform? dotTranslate = null;
            FrameworkElement? dotsHost = FindDescendantByName(slot, "RunningDotsHost");
            if (dotsHost is not null)
            {
                dotTranslate = new TranslateTransform(0.0, 0.0);
                dotsHost.RenderTransform = dotTranslate;
            }

            _animationController.RegisterSlot(item, slot, scale, translate, dotTranslate);
            _animationController.RefreshSlotCenters(DockContentPanel);

            // Grow-in animation (0.6 -> 1.0, 200ms) for newly opened unpinned running apps,
            // with running dots fading in cleanly after the grow-in completes.
            if (item.Kind == DockItemKind.RunningApp && GlassWindowHelper.AreAnimationsEnabled())
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(200);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.6, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.6, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });

                if (dotsHost is not null)
                {
                    dotsHost.Opacity = 0.0;
                    var dotFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(140))
                    {
                        BeginTime = dur,
                        EasingFunction = ease,
                        FillBehavior = FillBehavior.Stop
                    };
                    dotFade.Completed += (_, _) => dotsHost.Opacity = 1.0;
                    dotsHost.BeginAnimation(OpacityProperty, dotFade);
                }
            }
        }
    }

    private void OnDockItemUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: not null } slot)
        {
            _animationController.UnregisterSlot(slot.DataContext);
            if (slot.DataContext is DockItemModel item)
            {
                _itemSlotElements.Remove(item);
                _shrinkingOutItems.Remove(item);
            }
        }
    }

    private void OnDockItemKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: DockItemModel item } anchor)
            {
                ActivateDockItem(anchor, item, forceNewInstance: (Keyboard.Modifiers & ModifierKeys.Control) != 0);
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

    private void OnDockItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Middle-click opens a new instance
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { DataContext: DockItemModel item } anchor)
        {
            e.Handled = true;
            ActivateDockItem(anchor, item, forceNewInstance: true);
        }
    }

    private void OnDockItemLeftClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DockItemModel item } anchor)
        {
            bool forceNew = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            ActivateDockItem(anchor, item, forceNew);
        }
    }

    private void ActivateDockItem(FrameworkElement anchor, DockItemModel item, bool forceNewInstance)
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

        if (item.IsTargetMissing)
        {
            OpenSettingsWindow(item.Id);
            return;
        }

        // Multiple windows grouped into one icon -> open a compact glass window picker on normal click
        if (!forceNewInstance && !item.OpenNewInstance && item.IsRunning && item.Windows.Count > 1)
        {
            OpenWindowPickerPopup(anchor, item);
            return;
        }

        bool launched = _runningAppsService.HandleDockItemClick(item, forceNewInstance);
        if (launched)
        {
            BeginLaunchSelection(item);
            _animationController.TriggerBounce(item);
            PlayIconGlowRipple(item, isLaunchRipple: true);
        }
    }

    private void BeginLaunchSelection(DockItemModel item)
    {
        foreach (var p in PinnedItems) { if (!ReferenceEquals(p, item)) p.IsLaunching = false; }
        foreach (var r in RunningItems) { if (!ReferenceEquals(r, item)) r.IsLaunching = false; }
        item.IsLaunching = true;

        // Keep plate active while app launches; clear once it takes focus or after 3.5s safety timeout
        _ = Task.Delay(3500).ContinueWith(_ =>
        {
            if (!_isClosing) Dispatcher.BeginInvoke(() => item.IsLaunching = false);
        });
    }

    private bool HasExclusiveDockOverlayOpen() =>
        HasActiveWidgetPopup || _quickLauncherOpen || _trayPopupOpen || _startMenuOpen || _winSearchOpen;

    private void SyncOverlaySelectionExclusivity()
    {
        if (HasExclusiveDockOverlayOpen())
        {
            foreach (var p in PinnedItems) { p.IsFocused = false; p.IsLaunching = false; }
            foreach (var r in RunningItems) { r.IsFocused = false; r.IsLaunching = false; }
        }
        else
        {
            ReconcileRunningApps(_runningAppsService.CurrentApps);
        }
    }

    private void PlayIconGlowRipple(DockItemModel item, bool isLaunchRipple)
    {
        if (!_itemSlotElements.TryGetValue(item, out var slotEl) || !slotEl.IsLoaded) return;
        PlayWhiteTapPulseOnElement(slotEl);
    }

    private bool IsBatterySaverVisualThrottle() =>
        _config.Appearance.Performance == PerformanceMode.BatterySaver
        || (_config.Appearance.Performance == PerformanceMode.Auto && GlassWindowHelper.IsBatterySaverActive());

    private void OnSuspendStateChanged(bool suspended, bool isFullscreen, string reason)
    {
        if (_isClosing) return;
        bool wasFullscreenHidden = _isFullscreenHidden;
        bool stateChanged = _isSuspended != suspended || _isFullscreenHidden != isFullscreen;
        if (!stateChanged) return;

        _isSuspended = suspended;

        if (suspended)
        {
            Logger.Info($"Suspend mode ON ({reason}, fullscreen={isFullscreen}): pausing backdrop capture, animations, and timers.");
            _liquidCaptureService.Stop();
            _animationController.EndPointerHover();
            DockPillBorder.ClearSpecularPointer();
            _widgetManager.SetSuspended(true);
            _runningAppsService.SetSuspended(true);
            _autoHideController.SetSuspended(true);

            if (isFullscreen && !wasFullscreenHidden)
            {
                _isFullscreenHidden = true;
                CloseActiveWidgetPopup();
                Topmost = false;
                if (_backdropWindow.IsVisible) _backdropWindow.Hide();
                AnimateFullscreenVisibility(hide: true);
            }
        }
        else
        {
            Logger.Info("Suspend mode OFF: resuming dock services.");
            _runningAppsService.SetSuspended(false);
            _widgetManager.SetSuspended(false);
            _autoHideController.SetSuspended(false);

            if (wasFullscreenHidden)
            {
                _isFullscreenHidden = false;
                Visibility = Visibility.Visible;
                Topmost = true;
                AnimateFullscreenVisibility(hide: false);
            }
            ApplyTheme(_themeService.CurrentPalette);
        }
    }

    private void AnimateFullscreenVisibility(bool hide)
    {
        bool isVertical = _config.Behavior.Position is DockPosition.Left or DockPosition.Right;
        double slideDistance = isVertical
            ? (DockPillBorder.ActualWidth > 0 ? DockPillBorder.ActualWidth : 72.0) + _effectiveEdgeMarginDip + SideMarginDip + 12.0
            : (DockPillBorder.ActualHeight > 0 ? DockPillBorder.ActualHeight : 72.0) + _effectiveEdgeMarginDip + BottomShadowMarginDip + 12.0;

        if (_config.Behavior.Position == DockPosition.Left) slideDistance = -slideDistance;

        var targetProp = isVertical ? TranslateTransform.XProperty : TranslateTransform.YProperty;
        if (isVertical) DockSlideTransform.Y = 0; else DockSlideTransform.X = 0;

        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            DockSlideTransform.BeginAnimation(targetProp, null);
            if (isVertical) DockSlideTransform.X = hide ? slideDistance : 0.0;
            else DockSlideTransform.Y = hide ? slideDistance : 0.0;
            if (hide) Visibility = Visibility.Hidden;
            return;
        }

        var anim = new DoubleAnimation
        {
            To = hide ? slideDistance : 0.0,
            Duration = TimeSpan.FromMilliseconds(hide ? 200 : 220),
            EasingFunction = new CubicEase { EasingMode = hide ? EasingMode.EaseInOut : EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            if (!_isClosing && hide && _isFullscreenHidden)
            {
                Visibility = Visibility.Hidden;
            }
        };
        DockSlideTransform.BeginAnimation(targetProp, anim);
    }

    /// <summary>
    /// Uniform neutral soft white pulse (white 30% -> 0%, scale 1.0 -> 1.25, 300ms) for ALL dock items.
    /// </summary>
    private void PlayWhiteTapPulseOnElement(DependencyObject root)
    {
        if (!GlassWindowHelper.AreAnimationsEnabled() || IsBatterySaverVisualThrottle()) return;
        if (FindPulseBorder(root) is not FrameworkElement ripple) return;

        var scale = ripple.RenderTransform as ScaleTransform ?? new ScaleTransform(1.0, 1.0);
        ripple.RenderTransform = scale;

        var dur = TimeSpan.FromMilliseconds(300);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation(0.30, 0.0, dur)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) =>
        {
            ripple.Opacity = 0.0;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        };

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 1.25, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 1.25, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        ripple.BeginAnimation(OpacityProperty, fade);
    }

    private static FrameworkElement? FindPulseBorder(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe && fe.Name.StartsWith("IconGlowRipple", StringComparison.Ordinal))
                return fe;
            var nested = FindPulseBorder(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void OpenWindowPickerPopup(FrameworkElement anchor, DockItemModel item)
    {
        string popupKey = $"winpicker-{item.Id}";
        if (_activeWidgetPopup is not null && _activeWidgetPopup.OwnerWidgetId == popupKey)
        {
            CloseActiveWidgetPopup();
            return;
        }

        CloseActiveWidgetPopup();
        HasActiveWidgetPopup = true;

        var list = new StackPanel { Width = 280 };
        foreach (var win in item.Windows)
        {
            var capturedHwnd = win.Handle;
            var label = new TextBlock
            {
                Text = win.Title,
                FontSize = 13,
                FontWeight = win.IsFocused ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var btn = new Button { Content = label };
            btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassListRowButtonStyle");
            btn.Click += (_, _) =>
            {
                RunningAppsService.FocusWindow(capturedHwnd);
                CloseActiveWidgetPopup();
            };
            list.Children.Add(btn);
        }

        item.IsPopupOpen = true;
        var popup = new WidgetPopupWindow(popupKey, $"{item.Name} ({item.Windows.Count})", list, () =>
        {
            item.IsPopupOpen = false;
            if (ReferenceEquals(_activeWidgetPopup, null) || _activeWidgetPopup.OwnerWidgetId == popupKey)
            {
                _activeWidgetPopup = null;
                HasActiveWidgetPopup = false;
            }
        });

        _activeWidgetPopup = popup;
        popup.ShowAnchoredTo(anchor, _config.Behavior.Position);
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
                        NativeMethods.SHEmptyRecycleBin(new WindowInteropHelper(this).Handle, null, 0);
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
        var menu = new ContextMenu { Style = (Style)Application.Current.Resources["GlassContextMenuStyle"] };
        var itemStyle = (Style)Application.Current.Resources["GlassMenuItemStyle"];

        var openNew = new MenuItem { Header = "Open New Window", Style = itemStyle };
        openNew.Click += (_, _) =>
        {
            _animationController.TriggerBounce(item);
            PlayIconGlowRipple(item, isLaunchRipple: true);
            RunningAppsService.LaunchItem(item);
        };
        menu.Items.Add(openNew);
        if (item.IsPinned || !string.IsNullOrWhiteSpace(item.TargetPath))
        {
            var pin = new MenuItem { Header = item.IsPinned ? "Unpin" : "Pin to dock", Style = itemStyle };
            pin.Click += (_, _) =>
            {
                if (item.IsPinned) _config.PinnedApps.RemoveAll(p => p.Id == item.Id);
                else _config.PinnedApps.Add(new PinnedAppConfig
                {
                    Source = "user", Name = item.Name, TargetPath = item.TargetPath,
                    IsUwp = item.IsUwp, Type = item.ItemType, Visible = true
                });
                var app = (App)Application.Current;
                app.SettingsService?.NotifySettingChanged("Items", true);
                app.RefreshAllDocksFromSettings("Items");
            };
            menu.Items.Add(pin);
        }

        if (item.IsPinned)
        {
            var editInSettings = new MenuItem { Header = "Edit in Settings", Style = itemStyle };
            editInSettings.Click += (_, _) => OpenSettingsWindow(item.Id);
            menu.Items.Add(editInSettings);
        }

        if (item.IsRunning)
        {
            var closeWin = new MenuItem { Header = "Close Window", Style = itemStyle };
            closeWin.Click += (_, _) =>
            {
                if (_genieEffectService is { IsEnabled: true })
                {
                    IntPtr hwnd = item.ActiveWindowHandle != IntPtr.Zero && NativeMethods.IsWindow(item.ActiveWindowHandle)
                        ? item.ActiveWindowHandle
                        : item.WindowHandles.FirstOrDefault(NativeMethods.IsWindow);
                    if (hwnd != IntPtr.Zero && TryGetItemIconCenterPx(item, out var centerPx))
                    {
                        _genieEffectService.TryPlayGenie(hwnd, centerPx, _config.Behavior.Position, intoDock: true, isAutoHidden: _isAutoHidden);
                    }
                }
                RunningAppsService.CloseActiveWindow(item);
            };
            menu.Items.Add(closeWin);

            var quit = new MenuItem { Header = "Quit", Style = itemStyle };
            quit.Click += (_, _) => RunningAppsService.QuitApplication(item);
            menu.Items.Add(quit);
        }

        return menu;
    }

    private void RegisterWidgets()
    {
        _widgetManager.Register(new WidgetDescriptor("clock", "Clock & Calendar", "Live time tile with an interactive month calendar popup.", () => new ClockWidget(_config)));
        _widgetManager.Register(new WidgetDescriptor("media", "Spotify & Media", "Now playing info, album art, equalizer, and media transport controls.", () => new MediaWidget(_config)));
        _widgetManager.Register(new WidgetDescriptor("quicksettings", "Quick Settings", "Volume, brightness (if supported), Wi-Fi, Bluetooth, and battery.", () => new QuickSettingsWidget()));
        _widgetManager.Register(new WidgetDescriptor("weather", "Weather", "Live temperature and 3-day forecast via Open-Meteo.", () => new WeatherWidget(_config)));
        if (_isPrimaryInstance) _widgetManager.Register(new WidgetDescriptor("notes", "Sticky Notes", "Pastel-tinted multi-note editor autosaved locally to JSON.", () => new StickyNotesWidget()));
        _widgetManager.Register(new WidgetDescriptor("clipboard", "Clipboard History", "Captures the last 15 copied text snippets with one-click copy back.", () => new ClipboardWidget()));
        _widgetManager.Register(new WidgetDescriptor("pomodoro", "Pomodoro Timer", "25/5 focus timer with dock progress ring and completion alert.", () => new PomodoroWidget(_config)));
        _widgetManager.Register(new WidgetDescriptor("sysmon", "System Monitor", "Live CPU, RAM, and network speed sparkline graphs.", () => new SystemMonitorWidget()));
    }

    public void SyncWidgetsFromConfig()
    {
        if (_isClosing) return;
        CloseActiveWidgetPopup();
        var active = _widgetManager.SyncEnabledWidgets(_config.EnabledWidgets);
        WidgetSlots.Clear();
        foreach (var slot in active) WidgetSlots.Add(slot);
    }

    private void OnLauncherClick(object sender, RoutedEventArgs e) => ToggleQuickLauncher();

    public void ToggleQuickLauncher()
    {
        if (_isClosing) return;
        if (_quickLauncher is null)
        {
            _quickLauncher = new QuickLauncherWindow(_config, _iconCacheService);
            _quickLauncher.OpenStateChanged += open =>
            {
                if (_isClosing) return;
                Dispatcher.BeginInvoke(() =>
                {
                    _quickLauncherOpen = open;
                    SearchSelectionPlate.Tag = _quickLauncherOpen || _winSearchOpen;
                    SyncOverlaySelectionExclusivity();
                });
            };
        }
        _quickLauncher.ToggleOpen(DockPillBorder);
    }

    private void OnWidgetItemLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement slot) return;
        if (slot.ToolTip is ToolTip tip) tip.CustomPopupPlacementCallback = CenterToolTipAboveIcon;
        if (slot.DataContext is not null && FindDescendantByName(slot, "WidgetVisualHost") is UIElement host)
        {
            var (scale, translate) = AttachMutableTransforms(host);
            _animationController.RegisterSlot(slot.DataContext, slot, scale, translate);
            _animationController.RefreshSlotCenters(DockContentPanel);
        }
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
        if (sender is not FrameworkElement anchor || anchor.DataContext is not DockWidgetSlot slot) return;
        e.Handled = true;
        OpenWidgetSlotPopup(anchor, slot);
    }

    private void OpenWidgetSlotPopup(FrameworkElement anchor, DockWidgetSlot slot)
    {
        _animationController.TriggerBounce(slot);

        if (_activeWidgetPopup is not null && _activeWidgetPopup.OwnerWidgetId == slot.Id)
        {
            CloseActiveWidgetPopup();
            return;
        }

        CloseActiveWidgetPopup();

        UIElement? content = slot.SafeCreatePopup();
        if (content is null) return;

        HasActiveWidgetPopup = true;
        slot.IsPopupOpen = true;
        slot.SafeNotifyPopupOpened();
        SyncOverlaySelectionExclusivity();

        WidgetPopupWindow? popup = null;
        EventHandler syncDecoration = (_, _) =>
        {
            if (popup is not null)
                Dispatcher.BeginInvoke(() => popup.UpdateDecoration(slot.Widget.PopupTintBrush, slot.Widget.PopupBackdropImage));
        };
        slot.Widget.Updated += syncDecoration;

        popup = new WidgetPopupWindow(
            slot.Id,
            slot.Title,
            content,
            () =>
            {
                slot.IsPopupOpen = false;
                slot.Widget.Updated -= syncDecoration;
                slot.SafeNotifyPopupClosed();
                if (ReferenceEquals(_activeWidgetPopup, null) || _activeWidgetPopup.OwnerWidgetId == slot.Id)
                {
                    _activeWidgetPopup = null;
                    HasActiveWidgetPopup = false;
                }
                SyncOverlaySelectionExclusivity();
            },
            slot.Widget.PopupTintBrush,
            slot.Widget.PopupBackdropImage);

        _activeWidgetPopup = popup;
        popup.ShowAnchoredTo(anchor, _config.Behavior.Position);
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

        var dlItem = SystemItems.FirstOrDefault(s => s.Id == "system-downloads");
        if (dlItem is not null) dlItem.IsPopupOpen = true;
        popupRef = new WidgetPopupWindow("stack-downloads", "Downloads", view, () =>
        {
            if (dlItem is not null) dlItem.IsPopupOpen = false;
            if (ReferenceEquals(_activeWidgetPopup, null) || _activeWidgetPopup.OwnerWidgetId == "stack-downloads")
            {
                _activeWidgetPopup = null;
                HasActiveWidgetPopup = false;
            }
        });

        _activeWidgetPopup = popupRef;
        popupRef.ShowAnchoredTo(anchor, _config.Behavior.Position);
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

    private void OnDockPointerMove(object sender, MouseEventArgs e)
    {
        if (_isSuspended) return;
        Point pos = e.GetPosition(DockContentPanel);
        _animationController.UpdatePointer(_config.Behavior.Position == DockPosition.Bottom ? pos.X : pos.Y, DockContentPanel);
        if (IsBatterySaverVisualThrottle())
        {
            DockPillBorder.ClearSpecularPointer();
        }
        else
        {
            DockPillBorder.UpdateSpecularPointer(e.GetPosition(DockPillBorder));
        }
        _liquidCaptureService.SetPointerOver(true);
    }

    private void OnDockPointerLeave(object sender, MouseEventArgs e)
    {
        _animationController.EndPointerHover();
        DockPillBorder.ClearSpecularPointer();
        _liquidCaptureService.SetPointerOver(false);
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

        // 1. Match running apps to visible pinned items (one icon, never duplicated)
        bool overlayActive = HasExclusiveDockOverlayOpen();
        bool anyAppFocused = !overlayActive && runningGroups.Any(g => g.Windows.Any(w => w.IsFocused));
        foreach (var pinned in PinnedItems)
        {
            var match = runningGroups.FirstOrDefault(g => MatchesPinnedConfig(pinned.TargetPath, pinned.IsUwp, g));
            if (match is not null)
            {
                matchedGroupKeys.Add(match.GroupKey);
                pinned.IsRunning = true;
                bool focusedNow = !overlayActive && match.Windows.Any(w => w.IsFocused);
                pinned.IsFocused = focusedNow;
                if (focusedNow || anyAppFocused) pinned.IsLaunching = false;
                pinned.ProcessId = match.PrimaryProcessId;
                pinned.ProcessName = match.ProcessName;
                pinned.ActiveWindowHandle = match.ActiveWindowHandle;
                pinned.WindowCount = match.WindowHandles.Count;
                pinned.WindowHandles.Clear();
                pinned.WindowHandles.AddRange(match.WindowHandles);
                pinned.Windows.Clear();
                pinned.Windows.AddRange(match.Windows);
            }
            else
            {
                bool wasRunning = pinned.IsRunning;
                pinned.IsRunning = false;
                pinned.IsFocused = false;
                pinned.ProcessId = 0;
                pinned.ActiveWindowHandle = IntPtr.Zero;
                pinned.WindowCount = 0;
                pinned.WindowHandles.Clear();
                pinned.Windows.Clear();

                if (wasRunning)
                {
                    _animationController.TriggerAbsorb(pinned);
                    PlayIconGlowRipple(pinned, isLaunchRipple: false);
                }
            }
        }

        // 2. If ShowAllRunningApps is OFF, never list unpinned apps in the dock
        if (!_config.Behavior.ShowAllRunningApps)
        {
            for (int i = RunningItems.Count - 1; i >= 0; i--)
            {
                RemoveRunningItemWithShrinkOut(RunningItems[i]);
            }
            RunningAppsSeparator.Visibility = Visibility.Collapsed;
            return;
        }

        // 3. Reconcile unpinned running apps in their own section (in open order)
        var unpinnedGroups = runningGroups.Where(g => !matchedGroupKeys.Contains(g.GroupKey)).ToList();
        var activeKeys = new HashSet<string>(unpinnedGroups.Select(g => g.GroupKey), StringComparer.OrdinalIgnoreCase);

        for (int i = RunningItems.Count - 1; i >= 0; i--)
        {
            if (!activeKeys.Contains(RunningItems[i].Id))
            {
                RemoveRunningItemWithShrinkOut(RunningItems[i]);
            }
        }

        foreach (var group in unpinnedGroups)
        {
            var existing = RunningItems.FirstOrDefault(r => r.Id.Equals(group.GroupKey, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.IsRunning = true;
                existing.IsFocused = !overlayActive && group.Windows.Any(w => w.IsFocused);
                if (existing.IsFocused || anyAppFocused) existing.IsLaunching = false;
                existing.ProcessId = group.PrimaryProcessId;
                existing.ProcessName = group.ProcessName;
                existing.ActiveWindowHandle = group.ActiveWindowHandle;
                existing.WindowCount = group.WindowHandles.Count;
                existing.WindowHandles.Clear();
                existing.WindowHandles.AddRange(group.WindowHandles);
                existing.Windows.Clear();
                existing.Windows.AddRange(group.Windows);
            }
            else
            {
                var model = new DockItemModel
                {
                    Id = group.GroupKey,
                    Kind = DockItemKind.RunningApp,
                    ItemType = group.ExecutablePath.StartsWith("shell:") ? DockItemType.StoreApp : DockItemType.ClassicApp,
                    IsUwp = group.ExecutablePath.StartsWith("shell:"),
                    IsPinned = false,
                    IsRunning = true,
                    IsFocused = !overlayActive && group.Windows.Any(w => w.IsFocused),
                    Name = group.DisplayName,
                    TargetPath = group.ExecutablePath,
                    ProcessId = group.PrimaryProcessId,
                    ProcessName = group.ProcessName,
                    ActiveWindowHandle = group.ActiveWindowHandle,
                    WindowCount = group.WindowHandles.Count
                };
                model.WindowHandles.AddRange(group.WindowHandles);
                model.Windows.AddRange(group.Windows);

                RunningItems.Add(model);
                _ = LoadSingleItemIconAsync(model);
            }
        }

        RunningAppsSeparator.Visibility = (PinnedItems.Count > 0 && RunningItems.Count > 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// Smoothly shrinks an unpinned app icon out over 200ms when its last real window closes.
    /// </summary>
    private void RemoveRunningItemWithShrinkOut(DockItemModel item)
    {
        if (!_shrinkingOutItems.Add(item)) return;

        if (!GlassWindowHelper.AreAnimationsEnabled()
            || !_itemSlotElements.TryGetValue(item, out var slotEl)
            || !slotEl.IsLoaded)
        {
            _shrinkingOutItems.Remove(item);
            RunningItems.Remove(item);
            RunningAppsSeparator.Visibility = (PinnedItems.Count > 0 && RunningItems.Count > 0)
                ? Visibility.Visible
                : Visibility.Collapsed;
            return;
        }

        // Step 4: Absorb to 0.88 in 90ms with glow pulse, then shrink out over 200ms
        PlayIconGlowRipple(item, isLaunchRipple: false);
        slotEl.RenderTransformOrigin = new Point(0.5, 0.8);
        var scale = new ScaleTransform(1.0, 1.0);
        slotEl.RenderTransform = scale;

        var absorbDur = TimeSpan.FromMilliseconds(90);
        var shrinkDur = TimeSpan.FromMilliseconds(200);
        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };

        var absorbAnim = new DoubleAnimation(1.0, 0.88, absorbDur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        absorbAnim.Completed += (_, _) =>
        {
            var fade = new DoubleAnimation(1.0, 0.0, shrinkDur) { EasingFunction = easeIn };
            fade.Completed += (_, _) =>
            {
                _shrinkingOutItems.Remove(item);
                RunningItems.Remove(item);
                RunningAppsSeparator.Visibility = (PinnedItems.Count > 0 && RunningItems.Count > 0)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            };

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.88, 0.55, shrinkDur) { EasingFunction = easeIn });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.88, 0.55, shrinkDur) { EasingFunction = easeIn });
            slotEl.BeginAnimation(OpacityProperty, fade);
        };

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, absorbAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.88, absorbDur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private static readonly Dictionary<string, string> ShortcutTargets = new(StringComparer.OrdinalIgnoreCase);

    internal static string ResolveShortcut(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
        if (ShortcutTargets.TryGetValue(path, out var target)) return target;
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            link = ((dynamic)shell!).CreateShortcut(path);
            string resolved = ((dynamic)link).TargetPath;
            if (!string.IsNullOrWhiteSpace(resolved)) return ShortcutTargets[path] = resolved;
        }
        catch (Exception ex) { Logger.Warn($"Shortcut resolution failed: {ex.Message}"); }
        finally
        {
            if (link != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(link);
            if (shell != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
        }
        return ShortcutTargets[path] = path;
    }

    private static bool MatchesPinnedConfig(string? rawTargetPath, bool isUwp, RunningAppGroup running)
    {
        string pinnedPath = ResolveShortcut(Environment.ExpandEnvironmentVariables(rawTargetPath ?? string.Empty));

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

        if (pinnedExe.Equals("wt", StringComparison.OrdinalIgnoreCase)
            && running.ProcessName.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase))
            return true;

        if (pinnedExe.Equals("calc", StringComparison.OrdinalIgnoreCase)
            && running.ProcessName.Equals("CalculatorApp", StringComparison.OrdinalIgnoreCase))
            return true;

        if (pinnedExe.Equals("taskmgr", StringComparison.OrdinalIgnoreCase)
            && (running.ProcessName.Equals("Taskmgr", StringComparison.OrdinalIgnoreCase)
                || running.DisplayName.Contains("Task Manager", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (isUwp
            && pinnedPath.Contains("immersivecontrolpanel", StringComparison.OrdinalIgnoreCase)
            && running.ProcessName.Equals("SystemSettings", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private async Task LoadSingleItemIconAsync(DockItemModel item)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            int extractPx = Math.Max(96, (int)Math.Ceiling(IconSize * 1.6 * Math.Max(dpi.DpiScaleX, dpi.DpiScaleY)));
            var icon = await _iconCacheService.GetItemIconAsync(
                item.ItemType,
                item.TargetPath,
                item.IconPath,
                item.CustomIcon,
                item.Name,
                extractPx);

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

    private CustomPopupPlacement[] CenterToolTipAboveIcon(Size popupSize, Size targetSize, Point offset)
    {
        double extraLift = Math.Max(0.0, (_config.Appearance.MagnificationScale - 1.0) * IconSize) + 8.0;
        double x = (targetSize.Width - popupSize.Width) / 2.0;
        double y = -popupSize.Height - extraLift;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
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

    private static void TrimWorkingSetOnce()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            using var proc = Process.GetCurrentProcess();
            NativeMethods.SetProcessWorkingSetSize(proc.Handle, new IntPtr(-1), new IntPtr(-1));
        }
        catch
        {
            // Ignore.
        }
    }

    private void SyncGenieEffectHooks(bool enabled)
    {
        if (_genieEffectService is null) return;
        _genieEffectService.SetEnabled(enabled);

        if (enabled && !_genieHooksAttached)
        {
            _runningAppsService.WindowMinimizeChanged += OnWindowMinimizeChanged;
            _runningAppsService.ForegroundWindowChanged += OnForegroundWindowChanged;
            _runningAppsService.WindowDestroyed += OnWindowDestroyedForGenie;
            _genieHooksAttached = true;
        }
        else if (!enabled && _genieHooksAttached)
        {
            _runningAppsService.WindowMinimizeChanged -= OnWindowMinimizeChanged;
            _runningAppsService.ForegroundWindowChanged -= OnForegroundWindowChanged;
            _runningAppsService.WindowDestroyed -= OnWindowDestroyedForGenie;
            _genieHooksAttached = false;
        }
    }

    private void OnWindowMinimizeChanged(IntPtr hwnd, bool isMinimizing)
    {
        if (_isClosing || _genieEffectService is not { IsEnabled: true }) return;
        var item = FindDockItemByWindowHandle(hwnd);
        if (item is not null && TryGetItemIconCenterPx(item, out var centerPx))
        {
            _genieEffectService.TryPlayGenie(hwnd, centerPx, _config.Behavior.Position, intoDock: isMinimizing, isAutoHidden: _isAutoHidden);
        }
    }

    private void OnForegroundWindowChanged(IntPtr hwnd)
    {
        if (_isClosing || _genieEffectService is not { IsEnabled: true }) return;
        _genieEffectService.NotifyForegroundWindow(hwnd);
    }

    private void OnWindowDestroyedForGenie(IntPtr hwnd)
    {
        if (_isClosing || _genieEffectService is not { IsEnabled: true }) return;
        var item = FindDockItemByWindowHandle(hwnd);
        if (item is not null && TryGetItemIconCenterPx(item, out var centerPx))
        {
            _genieEffectService.TryPlayGenie(hwnd, centerPx, _config.Behavior.Position, intoDock: true, isAutoHidden: _isAutoHidden, useCacheOnly: true);
        }
        _genieEffectService.RemoveCachedSnapshot(hwnd);
    }

    private DockItemModel? FindDockItemByWindowHandle(IntPtr hwnd) =>
        PinnedItems.FirstOrDefault(i => i.WindowHandles.Contains(hwnd))
        ?? RunningItems.FirstOrDefault(i => i.WindowHandles.Contains(hwnd));

    private bool TryGetItemIconCenterPx(DockItemModel item, out Point centerPx)
    {
        centerPx = default;
        if (!_itemSlotElements.TryGetValue(item, out var slot) || !slot.IsLoaded || slot.ActualWidth <= 0)
            return false;
        try
        {
            centerPx = slot.PointToScreen(new Point(slot.ActualWidth * 0.5, slot.ActualHeight * 0.5));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void OnDockClosed(object? sender, EventArgs e)
    {
        _isClosing = true;

        CloseActiveWidgetPopup();
        _widgetManager.Dispose();

        if (_genieEffectService is not null)
        {
            SyncGenieEffectHooks(false);
            _genieEffectService.Dispose();
        }

        _autoHideController.HiddenStateChanged -= OnAutoHideStateChanged;
        _autoHideController.Dispose();
        _appBarHelper.Dispose();
        if (_isPrimaryInstance) TaskbarHelper.RestoreAllTaskbars();

        _runningAppsService.RunningAppsChanged -= OnRunningAppsChanged;
        _runningAppsService.ShellHostForegroundChanged -= OnShellHostForegroundChanged;
        _runningAppsService.Dispose();
        _liquidCaptureService.FrameUpdated -= OnLiquidBackdropFrameUpdated;
        _liquidCaptureService.CaptureFailed -= OnLiquidBackdropFailed;
        _liquidCaptureService.Dispose();
        _suspendMonitor.SuspendedChanged -= OnSuspendStateChanged;
        _suspendMonitor.Dispose();
        _animationController.Dispose();
        _themeService.ThemeChanged -= OnThemeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        if (_hwndSource is not null)
        {
            if (_launcherHotkeyRegistered)
            {
                NativeMethods.UnregisterHotKey(_hwndSource.Handle, QuickLauncherHotkeyId);
                _launcherHotkeyRegistered = false;
            }
            if (_settingsHotkeyRegistered)
            {
                NativeMethods.UnregisterHotKey(_hwndSource.Handle, SettingsHotkeyId);
                _settingsHotkeyRegistered = false;
            }
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        if (_quickLauncher is not null && _quickLauncher.IsLoaded) _quickLauncher.Close();
        if (_backdropWindow.IsLoaded) _backdropWindow.Close();
    }
}
