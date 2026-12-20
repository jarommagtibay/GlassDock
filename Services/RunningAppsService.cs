using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Services;

public sealed record RunningAppGroup(
    string GroupKey,
    string DisplayName,
    string ExecutablePath,
    string ProcessName,
    int PrimaryProcessId,
    List<IntPtr> WindowHandles,
    List<AppWindowEntry> Windows,
    IntPtr ActiveWindowHandle);

/// <summary>
/// Event-driven Win32 window enumerator and app lifecycle controller.
/// Uses SetWinEventHook (zero continuous polling) with a 180ms single-shot debounce
/// to track top-level non-cloaked app windows grouped by process.
/// </summary>
public sealed class RunningAppsService : IDisposable
{
    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "Shell_InputSwitchTopLevelWindow",
        "MultitaskingViewFrame",
        "ForegroundStaging",
        "DummyDWMListenerWindow",
        "EdgeUiInputTopWndClass",
        "NativeHWNDHost",
        "IME",
        "MSCTFIME UI"
    };

    private static readonly HashSet<string> IgnoredProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "TextInputHost",
        "SearchHost",
        "StartMenuExperienceHost",
        "ShellExperienceHost",
        "LockApp",
        "NVIDIA Overlay",
        "GameBar"
    };

    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounceTimer;
    private readonly DispatcherTimer _safetyRescanTimer;
    private readonly List<IntPtr> _hooks = [];
    // Keep delegate alive for the lifetime of hooks to prevent GC collection crashes!
    private readonly NativeMethods.WinEventDelegate _winEventCallback;
    private int _debounceScheduled;
    private string _lastStateFingerprint = string.Empty;
    private bool _isSuspended;
    private bool _disposed;

    public IReadOnlyList<RunningAppGroup> CurrentApps { get; private set; } = [];

    public event EventHandler<IReadOnlyList<RunningAppGroup>>? RunningAppsChanged;
    public event Action<bool, bool>? ShellHostForegroundChanged;
    public event Action<IntPtr, bool>? WindowMinimizeChanged;
    public event Action<IntPtr>? ForegroundWindowChanged;
    public event Action<IntPtr>? WindowDestroyed;

    private bool _lastStartMenuOpen;
    private bool _lastWinSearchOpen;
    private IntPtr _lastCheckedFgHwnd;
    private static readonly ConcurrentDictionary<uint, string> PidPathCache = new();

    public RunningAppsService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _winEventCallback = OnWinEvent;

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _debounceTimer.Tick += OnDebounceTick;

        // Lightweight 5-second safety re-scan (WinEventHooks handle instant changes; this is safety-net only)
        _safetyRescanTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _safetyRescanTimer.Tick += OnSafetyRescanTick;
    }

    public void Start()
    {
        if (_disposed || _hooks.Count > 0) return;

        InstallHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND);
        InstallHook(NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND);
        InstallHook(NativeMethods.EVENT_OBJECT_DESTROY, NativeMethods.EVENT_OBJECT_HIDE);
        InstallHook(NativeMethods.EVENT_OBJECT_CLOAKED, NativeMethods.EVENT_OBJECT_UNCLOAKED);

        RefreshNow(forceNotify: true);
        _safetyRescanTimer.Start();
    }

    private void InstallHook(uint eventMin, uint eventMax)
    {
        try
        {
            IntPtr hook = NativeMethods.SetWinEventHook(
                eventMin,
                eventMax,
                IntPtr.Zero,
                _winEventCallback,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

            if (hook != IntPtr.Zero)
            {
                _hooks.Add(hook);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to install WinEventHook ({eventMin:X}-{eventMax:X}).", ex);
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || _isSuspended || hwnd == IntPtr.Zero || idObject != NativeMethods.OBJID_WINDOW || idChild != 0)
        {
            return;
        }

        // Ignore child-control show/hide/destroy noise (only top-level windows affect the dock)
        if (eventType is NativeMethods.EVENT_OBJECT_SHOW or NativeMethods.EVENT_OBJECT_HIDE or NativeMethods.EVENT_OBJECT_DESTROY
            && NativeMethods.GetParent(hwnd) != IntPtr.Zero)
        {
            return;
        }

        // Dispatch lightweight lifecycle signals for optional Genie effect (no-op when unsubscribed)
        if (eventType == NativeMethods.EVENT_SYSTEM_MINIMIZESTART && WindowMinimizeChanged is { } minStart)
        {
            _dispatcher.BeginInvoke(() => minStart(hwnd, true));
        }
        else if (eventType == NativeMethods.EVENT_SYSTEM_MINIMIZEEND && WindowMinimizeChanged is { } minEnd)
        {
            _dispatcher.BeginInvoke(() => minEnd(hwnd, false));
        }
        else if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND && ForegroundWindowChanged is { } fgChanged)
        {
            _dispatcher.BeginInvoke(() => fgChanged(hwnd));
        }
        else if (eventType == NativeMethods.EVENT_OBJECT_DESTROY && WindowDestroyed is { } winDestroyed)
        {
            _dispatcher.BeginInvoke(() => winDestroyed(hwnd));
        }

        // Coalesce bursts from background browsers/Electron apps before touching the UI Dispatcher
        if (Interlocked.Exchange(ref _debounceScheduled, 1) != 0)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            ScheduleDebouncedRefresh();
        }
        else
        {
            _dispatcher.BeginInvoke(ScheduleDebouncedRefresh);
        }
    }

    private void ScheduleDebouncedRefresh()
    {
        if (_disposed) return;
        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        Interlocked.Exchange(ref _debounceScheduled, 0);
        RefreshNow(forceNotify: false);
    }

    private void OnSafetyRescanTick(object? sender, EventArgs e)
    {
        if (_isSuspended) return;
        RefreshNow(forceNotify: false);
    }

    public void SetSuspended(bool suspended)
    {
        if (_disposed || _isSuspended == suspended) return;
        _isSuspended = suspended;
        if (suspended)
        {
            _safetyRescanTimer.Stop();
            _debounceTimer.Stop();
            Interlocked.Exchange(ref _debounceScheduled, 0);
        }
        else
        {
            _safetyRescanTimer.Start();
            RefreshNow(forceNotify: false);
        }
    }

    public void RefreshNow(bool forceNotify = true)
    {
        if (_disposed) return;

        try
        {
            CheckShellHostForeground();

            var groups = EnumerateRunningApps();
            string fp = ComputeFingerprint(groups);
            if (!forceNotify && fp == _lastStateFingerprint)
            {
                return;
            }

            _lastStateFingerprint = fp;
            CurrentApps = groups;
            RunningAppsChanged?.Invoke(this, groups);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to enumerate running apps.", ex);
        }
    }

    private void CheckShellHostForeground()
    {
        if (ShellHostForegroundChanged is null) return;

        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == _lastCheckedFgHwnd) return;
        _lastCheckedFgHwnd = fg;

        bool startOpen = false;
        bool searchOpen = false;
        if (fg != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
            if (pid != 0)
            {
                string proc = GetProcessNameFallback((int)pid);
                if (proc.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase))
                    startOpen = true;
                else if (proc.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)
                         || proc.Equals("SearchApp", StringComparison.OrdinalIgnoreCase))
                    searchOpen = true;
            }
        }

        if (startOpen != _lastStartMenuOpen || searchOpen != _lastWinSearchOpen)
        {
            _lastStartMenuOpen = startOpen;
            _lastWinSearchOpen = searchOpen;
            ShellHostForegroundChanged.Invoke(startOpen, searchOpen);
        }
    }

    private static string ComputeFingerprint(List<RunningAppGroup> groups)
    {
        var sb = new StringBuilder(256);
        foreach (var g in groups)
        {
            sb.Append(g.GroupKey).Append(':').Append(g.ActiveWindowHandle.ToInt64()).Append('[');
            foreach (var h in g.WindowHandles) sb.Append(h.ToInt64()).Append(',');
            sb.Append("];");
        }
        return sb.ToString();
    }

    private List<RunningAppGroup> EnumerateRunningApps()
    {
        IntPtr foregroundHwnd = NativeMethods.GetForegroundWindow();
        var grouped = new Dictionary<string, (string DisplayName, string ExePath, string ProcName, int Pid, List<IntPtr> Handles, List<AppWindowEntry> Windows, IntPtr ActiveHwnd)>(
            StringComparer.OrdinalIgnoreCase);

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!TryQualifyAltTabWindow(hwnd, out string className, out int width, out int height, out string passedRules))
                {
                    return true;
                }

                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0) return true;

                bool isOwnSettingsWindow = false;
                if (pid == _ownProcessId)
                {
                    // Allow GlassDock's standalone Settings window to appear in the dock while open;
                    // exclude the dock itself, backdrop, popups, tooltips, and Quick Launcher.
                    string ownTitle = GetWindowTitle(hwnd);
                    if (!ownTitle.Equals("GlassDock Settings", StringComparison.Ordinal))
                    {
                        return true;
                    }
                    isOwnSettingsWindow = true;
                }

                string exePath = QueryProcessPath(pid);
                string procName = !string.IsNullOrEmpty(exePath)
                    ? Path.GetFileNameWithoutExtension(exePath)
                    : GetProcessNameFallback((int)pid);

                // Elevated/protected fallback: match well-known system tools like Task Manager even if path query is restricted
                if (string.IsNullOrWhiteSpace(procName) && className.Equals("TaskManagerWindow", StringComparison.OrdinalIgnoreCase))
                {
                    procName = "Taskmgr";
                    if (string.IsNullOrWhiteSpace(exePath))
                    {
                        exePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Taskmgr.exe");
                    }
                }
                else if (string.IsNullOrWhiteSpace(exePath) && procName.Equals("Taskmgr", StringComparison.OrdinalIgnoreCase))
                {
                    exePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Taskmgr.exe");
                }

                // Strict UWP / ApplicationFrameHost verification:
                // Only keep an ApplicationFrameHost frame if it hosts a REAL visible, uncloaked child app window.
                if (procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
                    || className.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryFindVisibleHostedUwpProcess(hwnd, pid, out uint childPid))
                    {
                        return true;
                    }

                    string childExe = QueryProcessPath(childPid);
                    if (string.IsNullOrEmpty(childExe))
                    {
                        return true;
                    }

                    pid = childPid;
                    exePath = childExe;
                    procName = Path.GetFileNameWithoutExtension(exePath);
                    passedRules += ", HostedUwpVisible";
                }

                if (string.IsNullOrWhiteSpace(procName) || IgnoredProcessNames.Contains(procName))
                {
                    return true;
                }

                string title = GetWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(title)) return true;

                var (isElevated, integrityLevel) = ElevationHelper.InspectProcessElevation(pid);

                if (exePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
                    || className.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
                    exePath = StoreTarget(pid) ?? exePath;

                string groupKey = isOwnSettingsWindow
                    ? "glassdock-settings"
                    : !string.IsNullOrWhiteSpace(exePath)
                        ? exePath.ToLowerInvariant()
                        : procName.ToLowerInvariant();

                if (!grouped.TryGetValue(groupKey, out var entry))
                {
                    string displayName = isOwnSettingsWindow
                        ? "GlassDock Settings"
                        : DeriveFriendlyAppName(exePath, procName, title);
                    entry = (displayName, exePath, procName, (int)pid, new List<IntPtr>(), new List<AppWindowEntry>(), hwnd);
                    grouped[groupKey] = entry;
                }

                entry.Handles.Add(hwnd);
                entry.Windows.Add(new AppWindowEntry(
                    hwnd,
                    title,
                    hwnd == foregroundHwnd,
                    className,
                    procName,
                    width,
                    height,
                    passedRules,
                    isElevated,
                    integrityLevel));

                if (hwnd == foregroundHwnd)
                {
                    grouped[groupKey] = entry with { ActiveHwnd = hwnd };
                }
            }
            catch
            {
                // Ignore transient windows disappearing mid-enumeration.
            }

            return true;
        }, IntPtr.Zero);

        return grouped
            .Select(kvp => new RunningAppGroup(
                kvp.Key,
                kvp.Value.DisplayName,
                kvp.Value.ExePath,
                kvp.Value.ProcName,
                kvp.Value.Pid,
                kvp.Value.Handles,
                kvp.Value.Windows,
                kvp.Value.ActiveHwnd))
            .ToList();
    }

    /// <summary>
    /// Strict Windows Alt+Tab eligibility check:
    /// Visible, !Cloaked, Unowned (or WS_EX_APPWINDOW), !WS_EX_TOOLWINDOW (unless WS_EX_APPWINDOW),
    /// Non-empty title, Size > 50x50 (checking normal placement for minimized windows), !Shell chrome.
    /// </summary>
    private static bool TryQualifyAltTabWindow(
        IntPtr hwnd,
        out string className,
        out int width,
        out int height,
        out string passedRules)
    {
        className = string.Empty;
        width = 0;
        height = 0;
        passedRules = string.Empty;

        // 1. Visible (automatically filters hidden & minimized-to-tray background windows)
        if (!NativeMethods.IsWindowVisible(hwnd)) return false;

        // 2. Non-empty title
        if (NativeMethods.GetWindowTextLength(hwnd) <= 0) return false;

        // 3. Not cloaked (DWMWA_CLOAKED == 0)
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
            && cloaked != 0)
        {
            return false;
        }

        // 4. Extended style: reject WS_EX_TOOLWINDOW unless WS_EX_APPWINDOW is explicitly set
        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        bool isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
        bool isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
        if (isToolWindow && !isAppWindow) return false;

        // 5. Unowned (GW_OWNER == 0) unless WS_EX_APPWINDOW is set
        bool hasOwner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero;
        if (hasOwner && !isAppWindow) return false;

        // 6. Not Windows Shell chrome / placeholder classes
        className = GetWindowClassName(hwnd);
        if (string.IsNullOrWhiteSpace(className) || IgnoredWindowClasses.Contains(className)) return false;

        // 7. Real window size larger than 50x50 (use rcNormalPosition if minimized to taskbar)
        bool isMinimized = NativeMethods.IsIconic(hwnd);
        if (isMinimized)
        {
            var wp = new NativeMethods.WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
            if (!NativeMethods.GetWindowPlacement(hwnd, ref wp)) return false;
            width = wp.rcNormalPosition.Width;
            height = wp.rcNormalPosition.Height;
        }
        else
        {
            if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return false;
            width = rect.Width;
            height = rect.Height;
        }

        if (width <= 50 || height <= 50) return false;

        passedRules = isAppWindow
            ? $"Visible, !Cloaked, AppWindow, Size={width}x{height}{(isMinimized ? " (Minimized)" : "")}, !Shell"
            : $"Visible, !Cloaked, Unowned, !ToolWindow, Size={width}x{height}{(isMinimized ? " (Minimized)" : "")}, !Shell";
        return true;
    }

    private static bool TryFindVisibleHostedUwpProcess(IntPtr frameHwnd, uint framePid, out uint hostedPid)
    {
        uint foundPid = 0;
        NativeMethods.EnumChildWindows(frameHwnd, (child, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(child, out uint cpid);
            if (cpid != 0 && cpid != framePid && (NativeMethods.IsWindowVisible(child) || NativeMethods.IsIconic(frameHwnd)))
            {
                if (NativeMethods.DwmGetWindowAttribute(child, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
                    && cloaked != 0 && !NativeMethods.IsIconic(frameHwnd))
                {
                    return true;
                }

                foundPid = cpid;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        hostedPid = foundPid;
        return foundPid != 0;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, System.Text.StringBuilder value);

    private static string? StoreTarget(uint pid)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var id = new System.Text.StringBuilder(256);
            uint length = (uint)id.Capacity;
            return GetApplicationUserModelId(handle, ref length, id) == 0 && id.ToString().Contains('!')
                ? @"shell:AppsFolder\" + id : null;
        }
        finally { NativeMethods.CloseHandle(handle); }
    }

    private static string QueryProcessPath(uint pid)
    {
        if (PidPathCache.TryGetValue(pid, out string? cached)) return cached;

        IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return string.Empty;

        try
        {
            var sb = new StringBuilder(1024);
            uint capacity = (uint)sb.Capacity;
            if (NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref capacity))
            {
                string path = sb.ToString();
                if (PidPathCache.Count > 256) PidPathCache.Clear();
                PidPathCache[pid] = path;
                return path;
            }
        }
        catch
        {
            // Protected/system process
        }
        finally
        {
            NativeMethods.CloseHandle(hProc);
        }

        return string.Empty;
    }

    private static string GetProcessNameFallback(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        int len = NativeMethods.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        _ = NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        _ = NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static readonly ConcurrentDictionary<string, string> FriendlyNameCache = new(StringComparer.OrdinalIgnoreCase);

    private static string DeriveFriendlyAppName(string exePath, string procName, string windowTitle)
    {
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            if (FriendlyNameCache.TryGetValue(exePath, out string? cached))
            {
                return cached;
            }

            if (File.Exists(exePath))
            {
                try
                {
                    var ver = FileVersionInfo.GetVersionInfo(exePath);
                    string? found = !string.IsNullOrWhiteSpace(ver.FileDescription)
                        ? ver.FileDescription.Trim()
                        : (!string.IsNullOrWhiteSpace(ver.ProductName) ? ver.ProductName.Trim() : null);

                    if (!string.IsNullOrWhiteSpace(found))
                    {
                        FriendlyNameCache[exePath] = found;
                        return found;
                    }
                }
                catch
                {
                    // Fall back to process name / title
                }
            }
        }

        return !string.IsNullOrWhiteSpace(procName) ? procName : windowTitle;
    }

    /// <summary>
    /// Validates whether a configured dock item's target currently exists on disk.
    /// Website, ShellTarget, and StoreApp entries are always treated as valid.
    /// </summary>
    public static bool ValidateTargetExists(DockItemType type, string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return false;

        string trimmed = targetPath.Trim();
        if (type is DockItemType.Website or DockItemType.ShellTarget or DockItemType.StoreApp)
        {
            return true;
        }

        if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string expanded = Environment.ExpandEnvironmentVariables(trimmed);
        if (File.Exists(expanded) || Directory.Exists(expanded)) return true;

        // Also resolve bare executable names on PATH (e.g., wt.exe, cmd.exe, calc.exe)
        if (!expanded.Contains(Path.DirectorySeparatorChar) && !expanded.Contains(Path.AltDirectorySeparatorChar))
        {
            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        if (File.Exists(Path.Combine(dir.Trim(), expanded))) return true;
                    }
                    catch
                    {
                        // Ignore malformed PATH entries.
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Standard dock click behavior:
    /// - Force new instance (middle-click / Ctrl+click / OpenNewInstance) -> launch
    /// - Not running -> launch
    /// - Running & focused -> minimize
    /// - Running & unfocused/minimized -> restore & focus
    /// Returns true if a launch was initiated (so caller plays bounce animation).
    /// </summary>
    public bool HandleDockItemClick(DockItemModel item, bool forceNewInstance = false)
    {
        if (forceNewInstance || item.OpenNewInstance || !item.IsRunning || item.WindowHandles.Count == 0)
        {
            var (ok, _) = LaunchItemWithStatus(item);
            return ok;
        }

        IntPtr targetHwnd = item.ActiveWindowHandle != IntPtr.Zero && NativeMethods.IsWindow(item.ActiveWindowHandle)
            ? item.ActiveWindowHandle
            : item.WindowHandles.FirstOrDefault(NativeMethods.IsWindow);

        if (targetHwnd == IntPtr.Zero)
        {
            var (ok, _) = LaunchItemWithStatus(item);
            return ok;
        }

        var (targetElevated, integrity) = ElevationHelper.InspectWindowElevation(targetHwnd);
        if (targetElevated && !ElevationHelper.IsCurrentProcessElevated)
        {
            Logger.Warn($"Dock click on elevated target '{item.Name}' (hwnd=0x{targetHwnd.ToInt64():X}, elevated=True, integrity={integrity}): result=False, win32Err=5 (UIPI blocks focus/minimize).");
            ShowElevatedControlToast(item.Name);
            return false;
        }

        IntPtr foreground = NativeMethods.GetForegroundWindow();
        bool isFocused = item.WindowHandles.Contains(foreground) && !NativeMethods.IsIconic(targetHwnd);

        if (isFocused)
        {
            bool minOk = NativeMethods.ShowWindow(targetHwnd, NativeMethods.SW_MINIMIZE);
            int err = Marshal.GetLastWin32Error();
            Logger.Info($"Minimize '{item.Name}' (hwnd=0x{targetHwnd.ToInt64():X}, elevated={targetElevated}, integrity={integrity}): result={minOk}, win32Err={err}");
            return false;
        }

        FocusWindow(targetHwnd, item.Name);
        return false;
    }

    private static void ShowElevatedControlToast(string? appName)
    {
        string display = string.IsNullOrWhiteSpace(appName) ? "This app" : appName.Trim();
        SettingsService.ShowActionToast(
            $"{display} runs as administrator. Turn on 'Run GlassDock as administrator' in Settings > Dock to control it from the dock.",
            "Open Settings",
            () => (System.Windows.Application.Current as App)?.OpenSettingsAt("Dock", "Run GlassDock as administrator"));
    }

    public static void LaunchItem(DockItemModel item) => _ = LaunchItemWithStatus(item);

    /// <summary>
    /// Safe launcher for all 6 dock item types.
    /// Logs result, Win32 error code, and elevation; shows quiet toasts for UAC cancel (1223) or errors.
    /// </summary>
    public static (bool Launched, bool Cancelled) LaunchItemWithStatus(DockItemModel item, bool suppressGenericToast = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(item.TargetPath)) return (false, false);

            string expanded = Environment.ExpandEnvironmentVariables(item.TargetPath.Trim());
            string? workDir = string.IsNullOrWhiteSpace(item.WorkingDirectory)
                ? null
                : Environment.ExpandEnvironmentVariables(item.WorkingDirectory.Trim());

            if (workDir is not null && !Directory.Exists(workDir)) workDir = null;

            ProcessStartInfo psi;
            switch (item.ItemType)
            {
                case DockItemType.Website:
                    if (!Uri.TryCreate(expanded, UriKind.Absolute, out var uri)
                        || uri.Scheme is not ("http" or "https"))
                    {
                        Logger.Warn($"Blocked launching non-http(s) website target '{expanded}'.");
                        return (false, false);
                    }
                    psi = new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true };
                    break;

                case DockItemType.StoreApp:
                    string appTarget = expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                        ? expanded
                        : $"shell:AppsFolder\\{expanded}";
                    psi = new ProcessStartInfo { FileName = "explorer.exe", Arguments = appTarget, UseShellExecute = true };
                    break;

                case DockItemType.ShellTarget:
                    psi = expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                        ? new ProcessStartInfo { FileName = "explorer.exe", Arguments = expanded, UseShellExecute = true }
                        : new ProcessStartInfo { FileName = expanded, UseShellExecute = true };
                    break;

                case DockItemType.Folder:
                case DockItemType.File:
                    psi = new ProcessStartInfo { FileName = expanded, WorkingDirectory = workDir ?? string.Empty, UseShellExecute = true };
                    break;

                default:
                    if (item.IsUwp || expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    {
                        psi = new ProcessStartInfo { FileName = "explorer.exe", Arguments = expanded, UseShellExecute = true };
                    }
                    else
                    {
                        psi = new ProcessStartInfo
                        {
                            FileName = expanded,
                            Arguments = item.Arguments ?? string.Empty,
                            WorkingDirectory = workDir ?? (File.Exists(expanded) ? Path.GetDirectoryName(expanded) ?? string.Empty : string.Empty),
                            UseShellExecute = true
                        };
                        if (item.RunAsAdmin)
                        {
                            psi.Verb = "runas";
                        }
                    }
                    break;
            }

            using var started = Process.Start(psi);
            Logger.Info($"Launch '{item.Name}' ({psi.FileName}): result=ok, win32Err=0, runAsAdmin={item.RunAsAdmin}, selfElevated={ElevationHelper.IsCurrentProcessElevated}");
            return (true, false);
        }
        catch (Win32Exception wex)
        {
            Logger.Warn($"Launch '{item.Name}' ({item.TargetPath}): result=failed, win32Err={wex.NativeErrorCode}, elevated={item.RunAsAdmin}, message={wex.Message}");
            if (wex.NativeErrorCode == 1223) // ERROR_CANCELLED (UAC declined)
            {
                SettingsService.ShowQuietToast("Cancelled");
                return (false, true);
            }

            if (!suppressGenericToast)
            {
                SettingsService.ShowQuietToast($"Could not open {item.Name}: {wex.Message}");
            }
            return (false, false);
        }
        catch (Exception ex)
        {
            Logger.Error($"Launch '{item.Name}' ({item.TargetPath}): result=failed, elevated={item.RunAsAdmin}", ex);
            if (!suppressGenericToast)
            {
                SettingsService.ShowQuietToast($"Could not open {item.Name}: {ex.Message}");
            }
            return (false, false);
        }
    }

    public static void FocusWindow(IntPtr hwnd, string? appName = null)
    {
        try
        {
            if (!NativeMethods.IsWindow(hwnd))
            {
                Logger.Warn($"FocusWindow skipped (hwnd=0x{hwnd.ToInt64():X}): result=False, win32Err=1400 (ERROR_INVALID_WINDOW_HANDLE)");
                return;
            }

            var (targetElevated, integrity) = ElevationHelper.InspectWindowElevation(hwnd);
            if (targetElevated && !ElevationHelper.IsCurrentProcessElevated)
            {
                Logger.Warn($"FocusWindow skipped (hwnd=0x{hwnd.ToInt64():X}, elevated=True, integrity={integrity}): result=False, win32Err=5 (UIPI blocks SetForegroundWindow).");
                ShowElevatedControlToast(appName ?? GetWindowTitle(hwnd));
                return;
            }

            if (NativeMethods.IsIconic(hwnd))
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            }
            else
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
            }

            IntPtr fg = NativeMethods.GetForegroundWindow();
            uint fgThread = fg != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fg, out _) : 0;
            uint targetThread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
            uint currentThread = NativeMethods.GetCurrentThreadId();

            bool attachedFg = fgThread != 0 && fgThread != currentThread
                              && NativeMethods.AttachThreadInput(currentThread, fgThread, true);
            bool attachedTarget = targetThread != 0 && targetThread != currentThread
                                  && NativeMethods.AttachThreadInput(currentThread, targetThread, true);

            bool fgResult;
            int fgErr;
            try
            {
                NativeMethods.BringWindowToTop(hwnd);
                fgResult = NativeMethods.SetForegroundWindow(hwnd);
                fgErr = Marshal.GetLastWin32Error();
            }
            finally
            {
                if (attachedTarget) NativeMethods.AttachThreadInput(currentThread, targetThread, false);
                if (attachedFg) NativeMethods.AttachThreadInput(currentThread, fgThread, false);
            }

            Logger.Info($"FocusWindow '{appName ?? GetWindowTitle(hwnd)}' (hwnd=0x{hwnd.ToInt64():X}, elevated={targetElevated}, integrity={integrity}): result={fgResult}, win32Err={fgErr}");
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to focus target window.", ex);
        }
    }

    public static void CloseActiveWindow(DockItemModel item)
    {
        try
        {
            IntPtr hwnd = item.ActiveWindowHandle != IntPtr.Zero && NativeMethods.IsWindow(item.ActiveWindowHandle)
                ? item.ActiveWindowHandle
                : item.WindowHandles.FirstOrDefault(NativeMethods.IsWindow);

            if (hwnd == IntPtr.Zero)
            {
                Logger.Warn($"CloseWindow '{item.Name}': result=False, win32Err=1400 (no valid hwnd)");
                return;
            }

            var (targetElevated, integrity) = ElevationHelper.InspectWindowElevation(hwnd);
            if (targetElevated && !ElevationHelper.IsCurrentProcessElevated)
            {
                Logger.Warn($"CloseWindow '{item.Name}' (hwnd=0x{hwnd.ToInt64():X}, elevated=True, integrity={integrity}): result=False, win32Err=5 (UIPI blocks WM_CLOSE)");
                ShowElevatedControlToast(item.Name);
                return;
            }

            bool ok = NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            int err = Marshal.GetLastWin32Error();
            Logger.Info($"CloseWindow '{item.Name}' (hwnd=0x{hwnd.ToInt64():X}, elevated={targetElevated}, integrity={integrity}): result={ok}, win32Err={err}");
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to close window for '{item.Name}'.", ex);
        }
    }

    public static void QuitApplication(DockItemModel item)
    {
        try
        {
            bool anyBlockedByUipi = false;
            foreach (var hwnd in item.WindowHandles)
            {
                if (!NativeMethods.IsWindow(hwnd)) continue;

                var (targetElevated, integrity) = ElevationHelper.InspectWindowElevation(hwnd);
                if (targetElevated && !ElevationHelper.IsCurrentProcessElevated)
                {
                    Logger.Warn($"QuitApplication '{item.Name}' (hwnd=0x{hwnd.ToInt64():X}, elevated=True, integrity={integrity}): result=False, win32Err=5 (UIPI blocks WM_CLOSE)");
                    anyBlockedByUipi = true;
                    continue;
                }

                bool ok = NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                int err = Marshal.GetLastWin32Error();
                Logger.Info($"QuitApplication '{item.Name}' (hwnd=0x{hwnd.ToInt64():X}, elevated={targetElevated}, integrity={integrity}): result={ok}, win32Err={err}");
            }

            if (anyBlockedByUipi)
            {
                ShowElevatedControlToast(item.Name);
                return;
            }

            // If process has no responding window, request MainWindow close
            if (item.ProcessId > 0)
            {
                using var proc = Process.GetProcessById(item.ProcessId);
                if (!proc.HasExited)
                {
                    bool mainClosed = proc.CloseMainWindow();
                    Logger.Info($"QuitApplication CloseMainWindow '{item.Name}' (pid={item.ProcessId}): result={mainClosed}");
                }
            }
        }
        catch (Win32Exception wex)
        {
            Logger.Warn($"QuitApplication '{item.Name}': result=False, win32Err={wex.NativeErrorCode}, message={wex.Message}");
            if (wex.NativeErrorCode == 5 && !ElevationHelper.IsCurrentProcessElevated)
            {
                ShowElevatedControlToast(item.Name);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to quit '{item.Name}'.", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _debounceTimer.Stop();
        _debounceTimer.Tick -= OnDebounceTick;
        _safetyRescanTimer.Stop();
        _safetyRescanTimer.Tick -= OnSafetyRescanTick;

        foreach (var hook in _hooks)
        {
            try
            {
                NativeMethods.UnhookWinEvent(hook);
            }
            catch
            {
                // Ignore unhook errors during shutdown.
            }
        }
        _hooks.Clear();
    }
}
