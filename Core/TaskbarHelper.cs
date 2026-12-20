using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using GlassDock.Models;

namespace GlassDock.Core;

/// <summary>
/// Crash-safe, event-driven controller for hiding and restoring the native Windows taskbar
/// across primary (Shell_TrayWnd) and secondary (Shell_SecondaryTrayWnd) monitors.
/// - Uses SetWinEventHook(EVENT_OBJECT_SHOW) to re-hide if Explorer re-shows the taskbar (zero polling).
/// - Handles TaskbarCreated (Explorer restart), display, and DPI changes cleanly.
/// - RestoreAllTaskbars() is idempotent and safe to invoke from exit/crash/session-end handlers.
/// - Also provides Windows shell keyboard shortcuts for Start, Search, Task View, Notification Center, and Show Desktop.
/// </summary>
public static class TaskbarHelper
{
    private static readonly object SyncRoot = new();
    private static readonly string Marker = Path.Combine(Logger.AppDataDirectory, "taskbar-hidden");
    private static bool _shouldStayHidden;
    private static bool _isHiddenByUs;
    private static IntPtr _showEventHook;
    private static NativeMethods.WinEventDelegate? _showEventDelegate;

    public static bool IsHiddenByUs
    {
        get
        {
            lock (SyncRoot) return _isHiddenByUs;
        }
    }

    public readonly record struct AutoFitDockMetrics(
        double IconSizeDip,
        double EdgeMarginDip,
        double PillPadHorizontalDip,
        double PillPadTopDip,
        double PillPadBottomDip,
        double DotStripMarginDip,
        double ExpectedTotalThicknessDip);

    /// <summary>
    /// Measures the native Windows taskbar thickness per monitor in physical pixels while visible:
    /// 1) Difference between monitor bounds and work area on its edge.
    /// 2) Fallback: Shell_TrayWnd / Shell_SecondaryTrayWnd rect intersecting the monitor, or ABM_GETTASKBARPOS.
    /// Returns only monitors where a real visible taskbar thickness was measured.
    /// </summary>
    internal static List<MonitorTaskbarMetric> MeasureVisibleTaskbars(IReadOnlyList<MonitorDescriptor> monitors)
    {
        var results = new List<MonitorTaskbarMetric>();
        if (IsHiddenByUs) return results;

        var trayRects = new List<NativeMethods.RECT>();
        foreach (var hwnd in FindAllTaskbarHandles())
        {
            if (NativeMethods.IsWindowVisible(hwnd) && NativeMethods.GetWindowRect(hwnd, out var tr) && tr.Width > 0 && tr.Height > 0)
            {
                trayRects.Add(tr);
            }
        }

        // Optional ABM_GETTASKBARPOS fallback for primary monitor
        NativeMethods.RECT abmRect = default;
        bool hasAbm = false;
        try
        {
            var abd = new NativeMethods.APPBARDATA { cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>() };
            if (NativeMethods.SHAppBarMessage(NativeMethods.ABM_GETTASKBARPOS, ref abd) != UIntPtr.Zero
                && abd.rc.Width > 0 && abd.rc.Height > 0)
            {
                abmRect = abd.rc;
                hasAbm = true;
            }
        }
        catch { }

        foreach (var mon in monitors)
        {
            int bottomDiff = Math.Max(0, mon.MonitorBoundsPx.Bottom - mon.WorkAreaPx.Bottom);
            int topDiff = Math.Max(0, mon.WorkAreaPx.Top - mon.MonitorBoundsPx.Top);
            int leftDiff = Math.Max(0, mon.WorkAreaPx.Left - mon.MonitorBoundsPx.Left);
            int rightDiff = Math.Max(0, mon.MonitorBoundsPx.Right - mon.WorkAreaPx.Right);

            int measuredPx = 0;
            DockPosition edge = DockPosition.Bottom;

            if (bottomDiff >= 24 && bottomDiff <= 240) { measuredPx = bottomDiff; edge = DockPosition.Bottom; }
            else if (leftDiff >= 24 && leftDiff <= 240) { measuredPx = leftDiff; edge = DockPosition.Left; }
            else if (rightDiff >= 24 && rightDiff <= 240) { measuredPx = rightDiff; edge = DockPosition.Right; }
            else if (topDiff >= 24 && topDiff <= 240) { measuredPx = topDiff; edge = DockPosition.Bottom; }

            // Fallback: Shell_TrayWnd / Shell_SecondaryTrayWnd rect overlapping this monitor
            if (measuredPx == 0)
            {
                foreach (var tr in trayRects)
                {
                    int cx = (tr.Left + tr.Right) / 2;
                    int cy = (tr.Top + tr.Bottom) / 2;
                    if (cx >= mon.MonitorBoundsPx.Left && cx <= mon.MonitorBoundsPx.Right
                        && cy >= mon.MonitorBoundsPx.Top && cy <= mon.MonitorBoundsPx.Bottom)
                    {
                        bool horizontal = tr.Width >= tr.Height;
                        int candidate = horizontal ? tr.Height : tr.Width;
                        if (candidate >= 24 && candidate <= 240)
                        {
                            measuredPx = candidate;
                            edge = horizontal
                                ? DockPosition.Bottom
                                : (cx < (mon.MonitorBoundsPx.Left + mon.MonitorBoundsPx.Right) / 2 ? DockPosition.Left : DockPosition.Right);
                            break;
                        }
                    }
                }
            }

            // Fallback: ABM_GETTASKBARPOS for primary monitor
            if (measuredPx == 0 && mon.IsPrimary && hasAbm)
            {
                bool horizontal = abmRect.Width >= abmRect.Height;
                int candidate = horizontal ? abmRect.Height : abmRect.Width;
                if (candidate >= 24 && candidate <= 240)
                {
                    measuredPx = candidate;
                    edge = DockPosition.Bottom;
                }
            }

            if (measuredPx > 0)
            {
                results.Add(new MonitorTaskbarMetric
                {
                    MonitorKey = mon.DeviceName,
                    ThicknessPx = measuredPx,
                    DpiScale = mon.DpiScale,
                    Edge = edge
                });
            }
        }

        return results;
    }

    /// <summary>
    /// Updates config.Behavior.MonitorTaskbarMetrics with any live visible taskbar measurements.
    /// Returns true if any metric was added or updated.
    /// </summary>
    internal static bool CaptureAndPersistTaskbarMetrics(DockConfig config)
    {
        var monitors = MonitorHelper.GetAllMonitors();
        var measured = MeasureVisibleTaskbars(monitors);
        if (measured.Count == 0) return false;

        bool changed = false;
        config.Behavior.MonitorTaskbarMetrics ??= [];
        foreach (var item in measured)
        {
            var existing = config.Behavior.MonitorTaskbarMetrics.FirstOrDefault(
                m => string.Equals(m.MonitorKey, item.MonitorKey, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                config.Behavior.MonitorTaskbarMetrics.Add(item);
                changed = true;
            }
            else if (existing.ThicknessPx != item.ThicknessPx
                     || Math.Abs(existing.DpiScale - item.DpiScale) > 0.01
                     || existing.Edge != item.Edge)
            {
                existing.ThicknessPx = item.ThicknessPx;
                existing.DpiScale = item.DpiScale;
                existing.Edge = item.Edge;
                changed = true;
            }
        }

        if (changed)
        {
            Logger.Info($"Measured native taskbar thickness: {string.Join(", ", measured.Select(m => $"{m.MonitorKey}={m.ThicknessPx}px@{m.DpiScale:0.##}x"))}");
        }
        return changed;
    }

    /// <summary>
    /// Resolves the target native taskbar thickness in physical pixels for a monitor:
    /// 1) Saved metric for that monitor (rescaled if DPI changed).
    /// 2) Fallback: 48 DIPs scaled by the monitor's effective DPI.
    /// </summary>
    internal static int ResolveNativeTaskbarThicknessPx(MonitorDescriptor monitor, IReadOnlyList<MonitorTaskbarMetric>? saved)
    {
        if (saved is not null && saved.Count > 0)
        {
            var match = saved.FirstOrDefault(m => string.Equals(m.MonitorKey, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
                        ?? (monitor.IsPrimary ? saved[0] : null);
            if (match is not null && match.ThicknessPx >= 24)
            {
                double savedDpi = match.DpiScale > 0.5 ? match.DpiScale : 1.0;
                double ratio = monitor.DpiScale / savedDpi;
                return Math.Clamp((int)Math.Round(match.ThicknessPx * ratio), 24, 320);
            }
        }

        return Math.Clamp((int)Math.Round(48.0 * Math.Max(0.75, monitor.DpiScale)), 24, 320);
    }

    /// <summary>
    /// Computes proportional icon size (28-56 DIPs), edge margin, and padding so
    /// pill height + edge margin fits cleanly inside reservedDip without overlapping maximized windows.
    /// </summary>
    internal static AutoFitDockMetrics ComputeAutoFitMetrics(double reservedDip, double configuredEdgeMarginDip)
    {
        double target = Math.Clamp(reservedDip, 32.0, 160.0);
        double edgeMargin = Math.Min(Math.Clamp(configuredEdgeMarginDip, 0.0, 48.0), Math.Max(2.0, Math.Floor(target * 0.12)));

        double padTop = Math.Clamp(Math.Floor(target * 0.07), 2.0, 8.0);
        double padBottom = Math.Clamp(Math.Floor(target * 0.05), 2.0, 6.0);
        double dotStrip = target <= 54.0 ? 5.0 : Math.Clamp(Math.Floor(target * 0.11), 5.0, 8.0);
        double padH = Math.Clamp(Math.Round(target * 0.17), 6.0, 12.0);

        double availableForIcon = target - edgeMargin - padTop - padBottom - dotStrip;
        if (availableForIcon < 28.0)
        {
            // Keep icon readable at 28 DIPs minimum by trimming margin/padding proportionally
            double deficit = 28.0 - availableForIcon;
            double cutEdge = Math.Min(edgeMargin - 2.0, deficit);
            if (cutEdge > 0) { edgeMargin -= cutEdge; deficit -= cutEdge; }
            double cutPad = Math.Min((padTop - 2.0) + (padBottom - 1.0), deficit);
            if (cutPad > 0)
            {
                double cTop = Math.Min(padTop - 2.0, Math.Ceiling(cutPad * 0.5));
                padTop -= cTop;
                padBottom = Math.Max(1.0, padBottom - (cutPad - cTop));
            }
            availableForIcon = target - edgeMargin - padTop - padBottom - dotStrip;
        }

        double iconSize = Math.Clamp(Math.Floor(availableForIcon), 28.0, 56.0);
        double total = iconSize + dotStrip + padTop + padBottom + edgeMargin;

        return new AutoFitDockMetrics(iconSize, edgeMargin, padH, padTop, padBottom, dotStrip, total);
    }

    public static void SetTaskbarHidden(bool hide)
    {
        if (hide)
        {
            HideAllTaskbars();
        }
        else
        {
            RestoreAllTaskbars();
        }
    }

    public static void HideAllTaskbars()
    {
        lock (SyncRoot)
        {
            _shouldStayHidden = true;
            EnsureTaskbarShowWatcherLocked();
            HideVisibleTaskbarsLocked();
        }
    }

    /// <summary>
    /// Called when Explorer restarts ("TaskbarCreated") or display/DPI changes.
    /// Re-hides the native taskbar immediately if replacement is active.
    /// </summary>
    public static void ReapplyIfHidden()
    {
        lock (SyncRoot)
        {
            if (!_shouldStayHidden) return;
            EnsureTaskbarShowWatcherLocked();
            HideVisibleTaskbarsLocked();
        }
    }

    public static void RestoreAllTaskbars(bool force = false)
    {
        lock (SyncRoot)
        {
            _shouldStayHidden = false;
            RemoveTaskbarShowWatcherLocked();

            bool hadMarker = File.Exists(Marker);
            if (!force && !_isHiddenByUs && !hadMarker) return;

            try
            {
                var handles = FindAllTaskbarHandles();
                foreach (var hwnd in handles)
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
                }

                if (hadMarker)
                {
                    try { File.Delete(Marker); } catch { }
                }

                _isHiddenByUs = false;
                Logger.Info("Native Windows taskbar restored.");
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to restore Windows taskbar.", ex);
            }
        }
    }

    private static void HideVisibleTaskbarsLocked()
    {
        try
        {
            Directory.CreateDirectory(Logger.AppDataDirectory);
            var targets = FindAllTaskbarHandles().Where(NativeMethods.IsWindowVisible).ToList();
            if (targets.Count == 0)
            {
                if (_isHiddenByUs && !File.Exists(Marker))
                {
                    File.WriteAllText(Marker, "GlassDock");
                }
                return;
            }

            File.WriteAllText(Marker, "GlassDock");
            foreach (var hwnd in targets)
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
            }

            _isHiddenByUs = true;
            Logger.Info($"Native Windows taskbar hidden ({targets.Count} bar(s)).");
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to hide Windows taskbar.", ex);
        }
    }

    private static void EnsureTaskbarShowWatcherLocked()
    {
        if (_showEventHook != IntPtr.Zero) return;
        try
        {
            _showEventDelegate = OnWinEventObjectShow;
            _showEventHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_SHOW,
                NativeMethods.EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _showEventDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not attach taskbar show watcher: {ex.Message}");
        }
    }

    private static void RemoveTaskbarShowWatcherLocked()
    {
        if (_showEventHook != IntPtr.Zero)
        {
            try { NativeMethods.UnhookWinEvent(_showEventHook); } catch { }
            _showEventHook = IntPtr.Zero;
        }
        _showEventDelegate = null;
    }

    private static void OnWinEventObjectShow(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero || !_shouldStayHidden) return;

        var cls = new StringBuilder(64);
        if (NativeMethods.GetClassName(hwnd, cls, cls.Capacity) <= 0) return;
        string name = cls.ToString();
        if (name.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
        {
            lock (SyncRoot)
            {
                if (_shouldStayHidden && NativeMethods.IsWindowVisible(hwnd))
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                    _isHiddenByUs = true;
                }
            }
        }
    }

    private static List<IntPtr> FindAllTaskbarHandles()
    {
        var handles = new List<IntPtr>(4);

        IntPtr primary = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            handles.Add(primary);
        }

        IntPtr secondary = IntPtr.Zero;
        while (true)
        {
            secondary = NativeMethods.FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null);
            if (secondary == IntPtr.Zero) break;
            handles.Add(secondary);
        }

        return handles;
    }

    #region Windows Shell Actions (Start, Search, Task View, Notification Center, Show Desktop)

    public static void OpenStartMenu() => SendWinCombo(null);
    public static void OpenWindowsSearch() => SendWinCombo(NativeMethods.VK_S);
    public static void OpenTaskView() => SendWinCombo(NativeMethods.VK_TAB);
    public static void OpenNotificationCenter() => SendWinCombo(NativeMethods.VK_N);
    public static void ToggleShowDesktop() => SendWinCombo(NativeMethods.VK_D);

    private static void SendWinCombo(ushort? secondVk)
    {
        try
        {
            var list = new List<NativeMethods.INPUT>(4)
            {
                MakeKeyInput(NativeMethods.VK_LWIN, keyUp: false)
            };
            if (secondVk.HasValue)
            {
                list.Add(MakeKeyInput(secondVk.Value, keyUp: false));
                list.Add(MakeKeyInput(secondVk.Value, keyUp: true));
            }
            list.Add(MakeKeyInput(NativeMethods.VK_LWIN, keyUp: true));

            NativeMethods.SendInput((uint)list.Count, [.. list], System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.INPUT>());
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not invoke Windows shell shortcut: {ex.Message}");
        }
    }

    private static NativeMethods.INPUT MakeKeyInput(ushort vk, bool keyUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0
            }
        }
    };

    #endregion
}
