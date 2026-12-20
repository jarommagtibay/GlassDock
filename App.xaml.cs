global using ThemeMode = GlassDock.Models.ThemeMode;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Services;
using GlassDock.Views;

namespace GlassDock;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\GlassDock.SingleInstance.v1";
    private const string OpenSettingsEventName = @"Local\GlassDock.OpenSettings.v1";

    private Mutex? _instanceMutex;
    private const string ExitEventName = @"Local\GlassDock.Exit.v1";
    private EventWaitHandle? _exitEvent;
    private EventWaitHandle? _openSettingsEvent;
    private ManualResetEventSlim? _shutdownSignal;
    private Thread? _ipcListenerThread;

    private DockConfig? _config;
    private ConfigService? _configService;
    private SettingsService? _settingsService;
    private ThemeService? _themeService;
    private IconCacheService? _iconCacheService;
    private TrayIconService? _trayIconService;
    private DockWindow? _primaryDock;
    private SettingsWindow? _settingsWindow;
    private readonly List<DockWindow> _secondaryDocks = [];

    public SettingsService? SettingsService => _settingsService;
    public DockWindow? PrimaryDock => _primaryDock;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);


        if (e.Args.Contains("--exit"))
        {
            if (EventWaitHandle.TryOpenExisting(ExitEventName, out var signal))
                using (signal) signal.Set();
            Shutdown();
            return;
        }

        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance && e.Args.Contains("--restarting"))
        {
            try { isFirstInstance = _instanceMutex.WaitOne(TimeSpan.FromSeconds(12)); }
            catch (AbandonedMutexException) { isFirstInstance = true; }
        }
        if (!isFirstInstance)
        {
            // Signal the running instance to open Settings and bring it to front!
            try
            {
                if (EventWaitHandle.TryOpenExisting(OpenSettingsEventName, out var existingEvent))
                {
                    existingEvent.Set();
                    existingEvent.Dispose();
                    Logger.Info("Signaled running GlassDock instance to open Settings.");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not signal existing GlassDock instance: {ex.Message}");
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        RegisterExceptionHandlers();
        bool forceRestore = e.Args.Contains("--restore-taskbar");
        TaskbarHelper.RestoreAllTaskbars(force: forceRestore);
        if (forceRestore) { Shutdown(); return; }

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

            StartSingleInstanceIpcListener();

            _configService = new ConfigService();
            _settingsService = new SettingsService();
            _config = await _settingsService.LoadAsync();

            // Measure native Windows taskbar thickness per monitor BEFORE hiding it
            if (TaskbarHelper.CaptureAndPersistTaskbarMetrics(_config))
            {
                _settingsService.ScheduleDebouncedSave();
            }

            if (_settingsService.IsFirstRun)
            {
                if (e.Args.Contains("--no-replace-taskbar"))
                {
                    _config.Behavior.HideWindowsTaskbar = false;
                    _config.Behavior.ReserveScreenSpace = false;
                    await _settingsService.SaveImmediateAsync();
                }

                if (_config.Behavior.LaunchAtStartup && !e.Args.Contains("--no-startup"))
                {
                    StartupService.SetEnabled(true);
                }
            }

            _themeService = new ThemeService(_config.Appearance);
            _iconCacheService = new IconCacheService();

            ApplyThemeResources(_themeService.CurrentPalette);
            _themeService.ThemeChanged += OnThemeChanged;

            // Always initialize System Tray icon BEFORE dock so tray & Settings work even if dock fails!
            _trayIconService = new TrayIconService(
                onOpenSettings: () => Dispatcher.BeginInvoke(() => OpenSettingsWindow()),
                onReload: () => Dispatcher.InvokeAsync(async () =>
                {
                    _settingsWindow?.Close();
                    await _settingsService.LoadAsync();
                    RefreshAllDocksFromSettings("All");
                }),
                onRestart: () => Dispatcher.BeginInvoke(RestartApplication),
                onExit: () => Dispatcher.BeginInvoke(() => Shutdown(0)));

            // Isolate dock startup so Settings and Tray still work if dock throws
            try
            {
                _primaryDock = new DockWindow(_config, _configService, _themeService, _iconCacheService, monitorIndex: 0, isPrimaryInstance: true);
                MainWindow = _primaryDock;
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                _primaryDock.Show();
                SyncMonitorDocks();
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
            }
            catch (Exception dockEx)
            {
                Logger.Error("Dock failed to start; continuing with Tray icon and Settings.", dockEx);
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                OpenSettingsWindow(showWelcomeBanner: true);
            }

            if (_settingsService.WasRecoveredFromCorruption)
            {
                SettingsService.ShowQuietToast("Settings were reset from backup or defaults");
            }

            // First run (no config file existed): open Settings automatically with calm welcome row
            if (_settingsService.IsFirstRun)
            {
                OpenSettingsWindow(showWelcomeBanner: true);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Fatal error during GlassDock startup.", ex);
            Shutdown(1);
        }
    }

    private void StartSingleInstanceIpcListener()
    {
        try
        {
            _openSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSettingsEventName);
            _shutdownSignal = new ManualResetEventSlim(false);
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
            WaitHandle[] handles = [_openSettingsEvent, _shutdownSignal.WaitHandle, _exitEvent];

            _ipcListenerThread = new Thread(() =>
            {
                while (true)
                {
                    int idx;
                    try { idx = WaitHandle.WaitAny(handles); }
                    catch (ObjectDisposedException) { break; }
                    if (idx == 2)
                    {
                        Dispatcher.BeginInvoke(() => Shutdown());
                        break;
                    }
                    if (idx == 0)
                    {
                        Dispatcher.BeginInvoke(() => OpenSettingsWindow());
                    }
                    else
                    {
                        break;
                    }
                }
            })
            {
                Name = "GlassDock.SingleInstance.IPC",
                IsBackground = true
            };
            _ipcListenerThread.Start();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not start single-instance IPC listener: {ex.Message}");
        }
    }

    /// <summary>
    /// Opens or focuses the single GlassDock Settings window, working even if the dock is hidden or failed.
    /// </summary>
    public void OpenSettingsWindow(string? editItemId = null, bool showWelcomeBanner = false)
    {
        if (_settingsService is null || _iconCacheService is null) return;

        if (_settingsWindow is not null && _settingsWindow.IsLoaded)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Show();
            _settingsWindow.Activate();
            var hwnd = new WindowInteropHelper(_settingsWindow).Handle;
            if (hwnd != IntPtr.Zero) RunningAppsService.FocusWindow(hwnd);

            if (!string.IsNullOrWhiteSpace(editItemId))
            {
                _settingsWindow.FocusAndEditItem(editItemId);
            }
            return;
        }

        IReadOnlyList<WidgetDescriptor> widgets = _primaryDock?.AvailableWidgets ?? [];
        _settingsWindow = new SettingsWindow(
            _settingsService,
            _iconCacheService,
            widgets,
            category => RefreshAllDocksFromSettings(category),
            showWelcomeBanner);

        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            NotifyRunningAppsChanged();
        };
        _settingsWindow.StateChanged += (_, _) => NotifyRunningAppsChanged();
        _settingsWindow.Show();
        _settingsWindow.Activate();
        NotifyRunningAppsChanged();

        var newHwnd = new WindowInteropHelper(_settingsWindow).Handle;
        if (newHwnd != IntPtr.Zero) RunningAppsService.FocusWindow(newHwnd);

        if (!string.IsNullOrWhiteSpace(editItemId))
        {
            _settingsWindow.FocusAndEditItem(editItemId);
        }
    }

    public void OpenSettingsAt(string pageKey, string? matchText = null)
    {
        OpenSettingsWindow();
        if (_settingsWindow is not null && !string.IsNullOrWhiteSpace(pageKey))
        {
            _settingsWindow.JumpToPageAndSetting(pageKey, matchText ?? string.Empty);
        }
    }

    public void NotifyRunningAppsChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _primaryDock?.RefreshRunningApps();
            foreach (var sec in _secondaryDocks)
            {
                sec.RefreshRunningApps();
            }
        }, DispatcherPriority.Background);
    }

    public void RestartApplication()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            PerformEmergencyCleanup();
            if (!string.IsNullOrWhiteSpace(exe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--restarting",
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed restarting GlassDock.", ex);
        }
        finally
        {
            Shutdown(0);
        }
    }

    private void OnDisplaysChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => RefreshAllDocksFromSettings("All"));

    public void SyncMonitorDocks()
    {
        if (_config is null || _configService is null || _themeService is null || _iconCacheService is null) return;

        foreach (var sec in _secondaryDocks)
        {
            try { if (sec.IsLoaded) sec.Close(); } catch { }
        }
        _secondaryDocks.Clear();

        if (!_config.Behavior.ShowOnAllMonitors) return;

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
        if (Dispatcher.CheckAccess()) ApplyThemeResources(palette);
        else Dispatcher.BeginInvoke(() => ApplyThemeResources(palette));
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

    private void OnProcessExit(object? sender, EventArgs e) => PerformEmergencyCleanup();
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e) => PerformEmergencyCleanup();

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.Error("Unhandled UI dispatcher exception.", e.Exception);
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
        GenieWindowEffectService.RestoreSystemMinAnimate();
        AppBarHelper.UnregisterAll();
        TaskbarHelper.RestoreAllTaskbars();
        Logger.Info("Emergency cleanup executed (AppBar unregistered, taskbar and animations restored).");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_instanceMutex == null) { base.OnExit(e); return; }
        foreach (var sec in _secondaryDocks)
        {
            try { if (sec.IsLoaded) sec.Close(); } catch { }
        }
        _secondaryDocks.Clear();

        if (_settingsWindow is not null && _settingsWindow.IsLoaded)
        {
            try { _settingsWindow.Close(); } catch { }
        }

        PerformEmergencyCleanup();

        _shutdownSignal?.Set();
        _ipcListenerThread?.Join(TimeSpan.FromMilliseconds(300));
        _exitEvent?.Dispose();
        _openSettingsEvent?.Dispose();
        _shutdownSignal?.Dispose();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        _trayIconService?.Dispose();
        _settingsService?.Dispose();

        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
            _themeService.Dispose();
        }

        _iconCacheService?.Dispose();

        if (_instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { }
            _instanceMutex.Dispose();
        }

        Logger.Info("GlassDock exited cleanly.");
        base.OnExit(e);
    }
}
