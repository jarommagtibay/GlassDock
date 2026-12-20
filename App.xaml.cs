using System.Threading;
using System.Windows;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Services;
using GlassDock.Views;

namespace GlassDock;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\GlassDock.SingleInstance.v1";

    private Mutex? _instanceMutex;
    private DockConfig? _config;
    private ConfigService? _configService;
    private ThemeService? _themeService;
    private IconCacheService? _iconCacheService;
    private DockWindow? _primaryDock;
    private readonly List<DockWindow> _secondaryDocks = [];

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        RegisterExceptionHandlers();

        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            Logger.Info("GlassDock is already running; exiting duplicate instance.");
            Shutdown(0);
            return;
        }

        try
        {
            Logger.Info($"Starting GlassDock (OS: {Environment.OSVersion.Version}, AcrylicSupported: {WindowBackdropHelper.IsAcrylicSupported})");

            _configService = new ConfigService();
            _config = await _configService.LoadAsync();

            _themeService = new ThemeService(_config.Appearance);
            _iconCacheService = new IconCacheService();

            ApplyThemeResources(_themeService.CurrentPalette);
            _themeService.ThemeChanged += OnThemeChanged;

            _primaryDock = new DockWindow(_config, _configService, _themeService, _iconCacheService, monitorIndex: 0, isPrimaryInstance: true);
            MainWindow = _primaryDock;
            ShutdownMode = ShutdownMode.OnMainWindowClose;

            _primaryDock.Show();
            SyncMonitorDocks();
        }
        catch (Exception ex)
        {
            Logger.Error("Fatal error during GlassDock startup.", ex);
            Shutdown(1);
        }
    }

    public void SyncMonitorDocks()
    {
        if (_config is null || _configService is null || _themeService is null || _iconCacheService is null)
        {
            return;
        }

        // Always close existing secondary docks before reconciling
        foreach (var sec in _secondaryDocks)
        {
            try
            {
                if (sec.IsLoaded) sec.Close();
            }
            catch
            {
                // Ignore.
            }
        }
        _secondaryDocks.Clear();

        if (!_config.Behavior.ShowOnAllMonitors)
        {
            return;
        }

        var monitors = MonitorHelper.GetAllMonitors();
        for (int i = 1; i < monitors.Count; i++)
        {
            var secondary = new DockWindow(_config, _configService, _themeService, _iconCacheService, monitorIndex: i, isPrimaryInstance: false);
            _secondaryDocks.Add(secondary);
            secondary.Show();
        }
    }

    public void RefreshAllDocksFromSettings()
    {
        if (_config is null || _themeService is null) return;

        _themeService.UpdateFromConfig(_config.Appearance);
        _primaryDock?.ReloadFromConfig();
        SyncMonitorDocks();
    }

    private void OnThemeChanged(object? sender, DockThemePalette palette)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyThemeResources(palette);
        }
        else
        {
            Dispatcher.BeginInvoke(() => ApplyThemeResources(palette));
        }
    }

    private void ApplyThemeResources(DockThemePalette palette)
    {
        Resources["DockSurfaceBrush"] = palette.DockSurfaceBrush;
        Resources["DockBorderBrush"] = palette.DockBorderBrush;
        Resources["DockTopHighlightBrush"] = palette.DockTopHighlightBrush;
        Resources["SeparatorBrush"] = palette.SeparatorBrush;
        Resources["TooltipBackgroundBrush"] = palette.TooltipBackgroundBrush;
        Resources["TooltipBorderBrush"] = palette.TooltipBorderBrush;
        Resources["TooltipForegroundBrush"] = palette.TooltipForegroundBrush;
        Resources["RunningDotBrush"] = palette.RunningDotBrush;
    }

    private void RegisterExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        SessionEnding += OnSessionEnding;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        PerformEmergencyCleanup();
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        PerformEmergencyCleanup();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.Error("Unhandled UI dispatcher exception.", e.Exception);
        // Keep dock alive for non-fatal UI glitches; Stage 4 will also ensure taskbar restoration on crash.
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Logger.Error("Unhandled AppDomain exception.", e.ExceptionObject as Exception);
        PerformEmergencyCleanup();
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logger.Error("Unobserved background task exception.", e.Exception);
        e.SetObserved();
    }

    private static void PerformEmergencyCleanup()
    {
        AppBarHelper.UnregisterAll();
        TaskbarHelper.RestoreAllTaskbars();
        Logger.Info("Emergency cleanup executed (AppBar unregistered, taskbar restored).");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        foreach (var sec in _secondaryDocks)
        {
            try
            {
                if (sec.IsLoaded) sec.Close();
            }
            catch
            {
                // Ignore.
            }
        }
        _secondaryDocks.Clear();

        PerformEmergencyCleanup();
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
            _themeService.Dispose();
        }

        _iconCacheService?.Dispose();

        if (_instanceMutex is not null)
        {
            try
            {
                _instanceMutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if not owned.
            }
            _instanceMutex.Dispose();
        }

        Logger.Info("GlassDock exited cleanly.");
        base.OnExit(e);
    }
}
