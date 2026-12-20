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
    private SettingsService? _settingsService;
    private ThemeService? _themeService;
    private IconCacheService? _iconCacheService;
    private TrayIconService? _trayIconService;
    private DockWindow? _primaryDock;
    private readonly List<DockWindow> _secondaryDocks = [];

    public SettingsService? SettingsService => _settingsService;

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
#if DEBUG
            if (e.Args.Any(a => a.Equals("--style-gallery", StringComparison.OrdinalIgnoreCase)))
            {
                _configService = new ConfigService();
                _config = await _configService.LoadAsync();
                _themeService = new ThemeService(_config.Appearance);
                ApplyThemeResources(_themeService.CurrentPalette);

                var gallery = new StyleGalleryWindow(_config.Appearance);
                MainWindow = gallery;
                ShutdownMode = ShutdownMode.OnMainWindowClose;

                int capIdx = Array.FindIndex(e.Args, a => a.Equals("--capture-dir", StringComparison.OrdinalIgnoreCase));
                if (capIdx >= 0 && capIdx + 1 < e.Args.Length)
                {
                    string outDir = e.Args[capIdx + 1];
                    gallery.Loaded += async (_, _) =>
                    {
                        await Task.Delay(350);
                        gallery.ApplyGalleryMode(isDark: true);
                        await Task.Delay(250);
                        gallery.SaveRenderedSnapshot(System.IO.Path.Combine(outDir, "gallery_dark.png"));

                        gallery.ApplyGalleryMode(isDark: false);
                        await Task.Delay(250);
                        gallery.SaveRenderedSnapshot(System.IO.Path.Combine(outDir, "gallery_light.png"));
                        gallery.Close();
                    };
                }

                gallery.Show();
                return;
            }
#endif
            Logger.Info($"Starting GlassDock (OS: {Environment.OSVersion.Version}, AcrylicSupported: {WindowBackdropHelper.IsAcrylicSupported})");

            _configService = new ConfigService();
            _settingsService = new SettingsService();
            _config = await _settingsService.LoadAsync();
            if (_settingsService.WasRecoveredFromCorruption)
            {
                SettingsService.ShowQuietToast("Settings were reset from backup or defaults");
            }

            _themeService = new ThemeService(_config.Appearance);
            _iconCacheService = new IconCacheService();

            ApplyThemeResources(_themeService.CurrentPalette);
            _themeService.ThemeChanged += OnThemeChanged;

            _primaryDock = new DockWindow(_config, _configService, _themeService, _iconCacheService, monitorIndex: 0, isPrimaryInstance: true);
            MainWindow = _primaryDock;
            ShutdownMode = ShutdownMode.OnMainWindowClose;

            _primaryDock.Show();
            SyncMonitorDocks();

            _trayIconService = new TrayIconService(
                onOpenSettings: () => Dispatcher.BeginInvoke(() => _primaryDock?.OpenSettingsWindow()),
                onReload: () => Dispatcher.BeginInvoke(() => RefreshAllDocksFromSettings("All")),
                onExit: () => Dispatcher.BeginInvoke(() => Shutdown(0)));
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

    public void RefreshAllDocksFromSettings(string category = "All")
    {
        if (_settingsService is null || _themeService is null) return;
        _config = _settingsService.Current;

        if (category is "All" or "Look")
        {
            _themeService.UpdateFromConfig(_config.Appearance);
        }

        bool reloadItems = category is "All" or "Items";
        bool reloadWidgets = category is "All" or "Widgets";

        _primaryDock?.ReloadFromConfig(reloadItems, reloadWidgets);

        if (category is "All" or "Dock")
        {
            SyncMonitorDocks();
        }
        else
        {
            foreach (var sec in _secondaryDocks)
            {
                sec.ReloadFromConfig(reloadItems, reloadWidgets);
            }
        }
    }

    public void OpenStyleGallery()
    {
#if DEBUG
        var gallery = new StyleGalleryWindow(_config?.Appearance);
        gallery.Show();
#endif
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
        ThemeService.ApplyToResources(Resources, palette);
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
        _trayIconService?.Dispose();

        if (_settingsService is not null)
        {
            _settingsService.Dispose();
        }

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
