using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Services;

public sealed class TrayIconItem
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Tooltip { get; init; } = string.Empty;
    public ImageSource? Icon { get; init; }
    public string GlyphFallback { get; init; } = "\uE71D";
    public IntPtr OwnerHwnd { get; init; }
    public uint Uid { get; init; }
    public uint CallbackMessage { get; init; }
    public bool IsElevated { get; init; }
    public bool IsVisibleInWindowsBar { get; init; }
    public bool IsSystemIcon { get; init; }
    public string SystemKind { get; init; } = string.Empty;
    public AutomationElement? UiaElement { get; init; }
    public string SourceMethod { get; init; } = string.Empty;

    public string DisplayTooltip => IsElevated
        ? $"{Title} — Runs as administrator"
        : (string.IsNullOrWhiteSpace(Tooltip) ? Title : Tooltip);

    public double DisplayOpacity => IsElevated && !ElevationHelper.IsCurrentProcessElevated ? 0.45 : 1.0;
}

public sealed record TrayEnumerationResult(
    string MethodUsed,
    IReadOnlyList<TrayIconItem> Items,
    string DiagnosticNote,
    AutomationElement? OverflowChevron);

/// <summary>
/// Best-effort system tray icon reader (refreshed ONLY on flyout open, TaskbarCreated, or Settings > Tray):
/// 1) Legacy shell ToolbarWindow32 (Shell_TrayWnd + NotifyIconOverflowWindow) via TB_GETBUTTON + ReadProcessMemory.
/// 2) Windows 11 XAML notification area via UI Automation (NotifyItemIcon + Privacy/System status indicators).
/// 3) Honest unavailable state when neither exposes icons (never fakes icons).
/// </summary>
public static class SystemTrayEnumerationService
{
    private const byte TBSTATE_HIDDEN = 0x08;
    private const uint NIN_SELECT = 0x0400;

    public static TrayEnumerationResult? LastResult { get; private set; }

    public static Task<TrayEnumerationResult> EnumerateAsync(IconCacheService iconCache, bool includeSystemStatusIcons = true) =>
        Task.Run(() =>
        {
            var res = EnumerateSync(iconCache, includeSystemStatusIcons);
            LastResult = res;
            return res;
        });

    public static TrayIconVisibility ResolveVisibility(
        TrayIconItem item,
        IReadOnlyList<TrayIconPreference>? prefs)
    {
        if (prefs is not null)
        {
            var match = prefs.FirstOrDefault(p => string.Equals(p.Key, item.Key, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.Visibility;
        }

        return item.IsVisibleInWindowsBar
            ? TrayIconVisibility.ShowInBar
            : TrayIconVisibility.KeepInFlyout;
    }

    private static TrayEnumerationResult EnumerateSync(IconCacheService iconCache, bool includeSystemStatusIcons)
    {
        // Method 1: Classic ToolbarWindow32 (Windows 10 / older Windows 11)
        try
        {
            var toolbarItems = TryEnumerateToolbarWindow32();
            if (toolbarItems.Count > 0)
            {
                return new TrayEnumerationResult(
                    "ToolbarWindow32",
                    toolbarItems,
                    "Read from Shell_TrayWnd and NotifyIconOverflowWindow via TB_GETBUTTON.",
                    null);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Tray Method 1 (ToolbarWindow32) failed: {ex.Message}");
        }

        // Method 2: Windows 11 XAML notification area via UI Automation
        try
        {
            var (uiaItems, chevron) = TryEnumerateWindows11Uia(iconCache, includeSystemStatusIcons);
            if (uiaItems.Count > 0)
            {
                return new TrayEnumerationResult(
                    "UIAutomation",
                    uiaItems,
                    "Read via UI Automation on Windows 11 XAML tray. Overflow icons populate only while Windows' native overflow is open; Win+B is ignored while the native taskbar is hidden.",
                    chevron);
            }

            if (chevron is not null)
            {
                return new TrayEnumerationResult(
                    "Unavailable",
                    [],
                    "Windows 11 XAML tray detected, but no exposed app tray icons were found. Turn off 'Hide Windows taskbar' in Settings > Dock to use the native tray.",
                    chevron);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Tray Method 2 (UI Automation) failed: {ex.Message}");
        }

        // Method 3/4: Honest unavailable state (never fake icons)
        return new TrayEnumerationResult(
            "Unavailable",
            [],
            "Tray icons aren't available on this Windows build. Turn off 'Hide Windows taskbar' in Settings > Dock to restore the native Windows tray.",
            null);
    }

    private static List<TrayIconItem> TryEnumerateToolbarWindow32()
    {
        var results = new List<TrayIconItem>();
        var toolbars = new List<(IntPtr Hwnd, bool InVisibleBar)>();

        IntPtr trayWnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (trayWnd != IntPtr.Zero)
        {
            IntPtr notify = NativeMethods.FindWindowEx(trayWnd, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero)
            {
                IntPtr pager = NativeMethods.FindWindowEx(notify, IntPtr.Zero, "SysPager", null);
                IntPtr tb = pager != IntPtr.Zero
                    ? NativeMethods.FindWindowEx(pager, IntPtr.Zero, "ToolbarWindow32", null)
                    : NativeMethods.FindWindowEx(notify, IntPtr.Zero, "ToolbarWindow32", null);
                if (tb != IntPtr.Zero) toolbars.Add((tb, true));
            }
        }

        IntPtr overflowWnd = NativeMethods.FindWindow("NotifyIconOverflowWindow", null);
        if (overflowWnd != IntPtr.Zero)
        {
            IntPtr ovTb = NativeMethods.FindWindowEx(overflowWnd, IntPtr.Zero, "ToolbarWindow32", null);
            if (ovTb != IntPtr.Zero) toolbars.Add((ovTb, false));
        }

        foreach (var (tbHwnd, inBar) in toolbars)
        {
            int count = (int)NativeMethods.SendMessage(tbHwnd, NativeMethods.TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt64();
            if (count <= 0 || count > 256) continue;

            NativeMethods.GetWindowThreadProcessId(tbHwnd, out uint explorerPid);
            if (explorerPid == 0) continue;

            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_VM_OPERATION | NativeMethods.PROCESS_VM_READ, false, explorerPid);
            if (hProc == IntPtr.Zero) continue;

            int tbSize = Marshal.SizeOf<NativeMethods.TBBUTTON64>();
            IntPtr remoteMem = NativeMethods.VirtualAllocEx(
                hProc, IntPtr.Zero, (UIntPtr)tbSize,
                NativeMethods.MEM_COMMIT | NativeMethods.MEM_RESERVE,
                NativeMethods.PAGE_READWRITE);

            if (remoteMem == IntPtr.Zero)
            {
                NativeMethods.CloseHandle(hProc);
                continue;
            }

            try
            {
                byte[] tbBuf = new byte[tbSize];
                byte[] tdBuf = new byte[Marshal.SizeOf<NativeMethods.TRAYDATA64>()];
                byte[] strBuf = new byte[512];

                for (int i = 0; i < count; i++)
                {
                    IntPtr ok = NativeMethods.SendMessage(tbHwnd, NativeMethods.TB_GETBUTTON, new IntPtr(i), remoteMem);
                    if (ok == IntPtr.Zero) continue;

                    if (!NativeMethods.ReadProcessMemory(hProc, remoteMem, tbBuf, (UIntPtr)tbBuf.Length, out _)) continue;
                    var btn = MemoryMarshal.Read<NativeMethods.TBBUTTON64>(tbBuf);
                    if ((btn.fsState & TBSTATE_HIDDEN) != 0 || btn.dwData == IntPtr.Zero) continue;

                    if (!NativeMethods.ReadProcessMemory(hProc, btn.dwData, tdBuf, (UIntPtr)tdBuf.Length, out _)) continue;
                    var td = MemoryMarshal.Read<NativeMethods.TRAYDATA64>(tdBuf);
                    if (td.hwnd == IntPtr.Zero || !NativeMethods.IsWindow(td.hwnd)) continue;

                    string tip = string.Empty;
                    if (btn.iString != IntPtr.Zero && NativeMethods.ReadProcessMemory(hProc, btn.iString, strBuf, (UIntPtr)strBuf.Length, out _))
                    {
                        tip = Encoding.Unicode.GetString(strBuf).Split('\0')[0].Trim();
                    }

                    string title = FirstLineOrFallback(tip, td.hwnd);
                    var (isElevated, _) = ElevationHelper.InspectWindowElevation(td.hwnd);
                    ImageSource? icon = ConvertHIconSafe(td.hIcon);

                    results.Add(new TrayIconItem
                    {
                        Key = NormalizeKey(title),
                        Title = title,
                        Tooltip = tip,
                        Icon = icon,
                        OwnerHwnd = td.hwnd,
                        Uid = td.uID,
                        CallbackMessage = td.uCallbackMessage,
                        IsElevated = isElevated,
                        IsVisibleInWindowsBar = inBar,
                        SourceMethod = "ToolbarWindow32"
                    });
                }
            }
            finally
            {
                NativeMethods.VirtualFreeEx(hProc, remoteMem, UIntPtr.Zero, NativeMethods.MEM_RELEASE);
                NativeMethods.CloseHandle(hProc);
            }
        }

        return results;
    }

    private static (List<TrayIconItem> Items, AutomationElement? Chevron) TryEnumerateWindows11Uia(
        IconCacheService iconCache,
        bool includeSystemStatusIcons)
    {
        var items = new List<TrayIconItem>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AutomationElement? chevron = null;
        var runningExes = SnapshotRunningProcessPaths();

        var notifyCond = new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon");

        IntPtr trayWnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (trayWnd != IntPtr.Zero)
        {
            var root = AutomationElement.FromHandle(trayWnd);
            if (root is not null)
            {
                var found = root.FindAll(TreeScope.Descendants, notifyCond);
                AppendUiaItems(found, items, seenKeys, runningExes, iconCache, visibleInBar: true);

                var sysCond = new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon");
                var sysButtons = root.FindAll(TreeScope.Descendants, sysCond);
                foreach (AutomationElement el in sysButtons)
                {
                    try
                    {
                        string raw = (el.Current.Name ?? string.Empty).Trim();
                        if (string.IsNullOrWhiteSpace(raw)) continue;

                        if (raw.Contains("Hidden Icons", StringComparison.OrdinalIgnoreCase))
                        {
                            chevron = el;
                            continue;
                        }

                        // Privacy indicator (e.g. Microphone / Camera in use) -> always expose like Windows 11 bar
                        if (raw.StartsWith("Privacy", StringComparison.OrdinalIgnoreCase)
                            || raw.Contains("Microphone", StringComparison.OrdinalIgnoreCase)
                            || raw.Contains("Camera", StringComparison.OrdinalIgnoreCase))
                        {
                            string title = raw.Contains("Camera", StringComparison.OrdinalIgnoreCase) ? "Camera in use" : "Microphone in use";
                            string key = NormalizeKey(title);
                            if (seenKeys.Add(key))
                            {
                                items.Add(new TrayIconItem
                                {
                                    Key = key,
                                    Title = title,
                                    Tooltip = raw.Replace("\r\n", " — ").Replace("\n", " — "),
                                    GlyphFallback = raw.Contains("Camera", StringComparison.OrdinalIgnoreCase) ? "\uE714" : "\uE720",
                                    IsVisibleInWindowsBar = true,
                                    IsSystemIcon = true,
                                    SystemKind = "Privacy",
                                    UiaElement = el,
                                    SourceMethod = "UIAutomation"
                                });
                            }
                            continue;
                        }

                        // Network / Volume / Battery system icons: only include when Quick Settings widget is OFF
                        if (!includeSystemStatusIcons) continue;

                        string? sysKind = null;
                        string sysGlyph = "\uE71D";
                        if (raw.StartsWith("Network", StringComparison.OrdinalIgnoreCase) || raw.Contains("Internet", StringComparison.OrdinalIgnoreCase))
                        {
                            sysKind = "Network";
                            sysGlyph = "\uE701";
                        }
                        else if (raw.StartsWith("Volume", StringComparison.OrdinalIgnoreCase) || raw.Contains("Speakers", StringComparison.OrdinalIgnoreCase))
                        {
                            sysKind = "Volume";
                            sysGlyph = "\uE767";
                        }
                        else if (raw.StartsWith("Battery", StringComparison.OrdinalIgnoreCase))
                        {
                            sysKind = "Battery";
                            sysGlyph = "\uE83F";
                        }

                        if (sysKind is not null && seenKeys.Add($"sys:{sysKind}"))
                        {
                            items.Add(new TrayIconItem
                            {
                                Key = $"sys:{sysKind}",
                                Title = sysKind,
                                Tooltip = raw.Replace("\r\n", " — ").Replace("\n", " — "),
                                GlyphFallback = sysGlyph,
                                IsVisibleInWindowsBar = true,
                                IsSystemIcon = true,
                                SystemKind = sysKind,
                                UiaElement = el,
                                SourceMethod = "UIAutomation"
                            });
                        }
                    }
                    catch { }
                }
            }
        }

        IntPtr overflowIsland = NativeMethods.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        if (overflowIsland != IntPtr.Zero)
        {
            var ovRoot = AutomationElement.FromHandle(overflowIsland);
            if (ovRoot is not null)
            {
                var ovFound = ovRoot.FindAll(TreeScope.Descendants, notifyCond);
                AppendUiaItems(ovFound, items, seenKeys, runningExes, iconCache, visibleInBar: false);
            }
        }

        return (items, chevron);
    }

    private static void AppendUiaItems(
        AutomationElementCollection found,
        List<TrayIconItem> items,
        HashSet<string> seenKeys,
        List<(string Name, string ExePath, bool IsElevated)> runningExes,
        IconCacheService iconCache,
        bool visibleInBar)
    {
        foreach (AutomationElement el in found)
        {
            try
            {
                string rawName = (el.Current.Name ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(rawName)) continue;

                string title = rawName.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? rawName;
                string key = NormalizeKey(title);
                if (string.IsNullOrWhiteSpace(title) || !seenKeys.Add(key)) continue;

                var (icon, isElevated) = TryMatchRunningAppMeta(title, runningExes, iconCache);

                items.Add(new TrayIconItem
                {
                    Key = key,
                    Title = title,
                    Tooltip = rawName.Replace("\r\n", " — ").Replace("\n", " — "),
                    Icon = icon,
                    IsElevated = isElevated,
                    IsVisibleInWindowsBar = visibleInBar,
                    UiaElement = el,
                    SourceMethod = "UIAutomation"
                });
            }
            catch
            {
                // Element disappeared during enumeration
            }
        }
    }

    private static List<(string Name, string ExePath, bool IsElevated)> SnapshotRunningProcessPaths()
    {
        var list = new List<(string Name, string ExePath, bool IsElevated)>();
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string procName = p.ProcessName;
                    var (isElev, _) = ElevationHelper.InspectProcessElevation((uint)p.Id);
                    IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)p.Id);
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        var sb = new StringBuilder(512);
                        uint len = (uint)sb.Capacity;
                        if (NativeMethods.QueryFullProcessImageName(h, 0, sb, ref len))
                        {
                            string path = sb.ToString();
                            if (!string.IsNullOrWhiteSpace(path))
                            {
                                list.Add((procName, path, isElev));
                            }
                        }
                    }
                    finally { NativeMethods.CloseHandle(h); }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
        return list;
    }

    private static (ImageSource? Icon, bool IsElevated) TryMatchRunningAppMeta(
        string trayTitle,
        List<(string Name, string ExePath, bool IsElevated)> runningExes,
        IconCacheService iconCache)
    {
        try
        {
            string firstToken = trayTitle.Split([' ', '-', '—', ':'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? trayTitle;
            if (firstToken.Length < 3) return (null, false);

            foreach (var (procName, exePath, isElevated) in runningExes)
            {
                if (procName.Equals(firstToken, StringComparison.OrdinalIgnoreCase)
                    || trayTitle.Contains(procName, StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileNameWithoutExtension(exePath).Equals(firstToken, StringComparison.OrdinalIgnoreCase))
                {
                    var img = iconCache.GetItemIconAsync(DockItemType.ClassicApp, exePath, null, null, trayTitle, 48).GetAwaiter().GetResult();
                    return (img, isElevated);
                }
            }
        }
        catch { }
        return (null, false);
    }

    public static void ForwardLeftClick(TrayIconItem item)
    {
        try
        {
            if (item.IsSystemIcon)
            {
                OpenSystemIconTarget(item);
                return;
            }

            if (item.IsElevated && !ElevationHelper.IsCurrentProcessElevated)
            {
                SettingsService.ShowQuietToast($"{item.Title} runs as administrator, so GlassDock can't click its tray icon.");
                return;
            }

            if (item.SourceMethod == "ToolbarWindow32" && item.OwnerHwnd != IntPtr.Zero && item.CallbackMessage != 0)
            {
                NativeMethods.SetForegroundWindow(item.OwnerHwnd);
                bool ok = NativeMethods.PostMessage(item.OwnerHwnd, item.CallbackMessage, new IntPtr(item.Uid), new IntPtr(NativeMethods.WM_LBUTTONUP));
                // Also support NOTIFYICON_VERSION_4 handlers expecting NIN_SELECT
                if (NativeMethods.GetCursorPos(out var pt))
                {
                    IntPtr wp = new((pt.Y << 16) | (pt.X & 0xFFFF));
                    IntPtr lp = new(((int)(item.Uid & 0xFFFF) << 16) | (int)(NIN_SELECT & 0xFFFF));
                    NativeMethods.PostMessage(item.OwnerHwnd, item.CallbackMessage, wp, lp);
                }
                Logger.Info($"Tray LeftClick '{item.Title}' (hwnd=0x{item.OwnerHwnd.ToInt64():X}): result={ok}, win32Err={Marshal.GetLastWin32Error()}");
                return;
            }

            if (item.UiaElement is not null && item.UiaElement.TryGetCurrentPattern(InvokePattern.Pattern, out object patternObj) && patternObj is InvokePattern invoke)
            {
                invoke.Invoke();
                Logger.Info($"Tray UIA Invoke '{item.Title}': result=ok");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Tray LeftClick '{item.Title}' failed: {ex.Message}");
        }
    }

    public static void ForwardRightClick(TrayIconItem item)
    {
        try
        {
            if (item.IsSystemIcon)
            {
                OpenSystemIconTarget(item);
                return;
            }

            if (item.IsElevated && !ElevationHelper.IsCurrentProcessElevated)
            {
                SettingsService.ShowQuietToast($"{item.Title} runs as administrator, so GlassDock can't open its tray menu.");
                return;
            }

            if (item.SourceMethod == "ToolbarWindow32" && item.OwnerHwnd != IntPtr.Zero && item.CallbackMessage != 0)
            {
                NativeMethods.SetForegroundWindow(item.OwnerHwnd);
                bool ok1 = NativeMethods.PostMessage(item.OwnerHwnd, item.CallbackMessage, new IntPtr(item.Uid), new IntPtr(NativeMethods.WM_RBUTTONUP));
                bool ok2 = NativeMethods.PostMessage(item.OwnerHwnd, item.CallbackMessage, new IntPtr(item.Uid), new IntPtr(NativeMethods.WM_CONTEXTMENU));
                Logger.Info($"Tray RightClick '{item.Title}' (hwnd=0x{item.OwnerHwnd.ToInt64():X}): rbtn={ok1}, ctx={ok2}, win32Err={Marshal.GetLastWin32Error()}");
                return;
            }

            if (item.UiaElement is not null)
            {
                SettingsService.ShowQuietToast($"Right-click menus aren't exposed by Windows 11's XAML tray for {item.Title}; left-click activates it.");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Tray RightClick '{item.Title}' failed: {ex.Message}");
        }
    }

    private static void OpenSystemIconTarget(TrayIconItem item)
    {
        string target = item.SystemKind switch
        {
            "Network" => "ms-settings:network",
            "Volume" => "ms-settings:sound",
            "Battery" => "ms-settings:powersleep",
            "Privacy" => "ms-settings:privacy-microphone",
            _ => string.Empty
        };

        if (!string.IsNullOrWhiteSpace(target))
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                return;
            }
            catch { }
        }

        if (item.UiaElement is not null && item.UiaElement.TryGetCurrentPattern(InvokePattern.Pattern, out object obj) && obj is InvokePattern inv)
        {
            try { inv.Invoke(); } catch { }
        }
    }

    public static void InvokeOverflowChevron(AutomationElement? chevron)
    {
        if (chevron is null) return;
        try
        {
            if (chevron.TryGetCurrentPattern(InvokePattern.Pattern, out object obj) && obj is InvokePattern invoke)
            {
                invoke.Invoke();
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed opening Windows tray overflow chevron: {ex.Message}");
        }
    }

    private static string NormalizeKey(string title) =>
        string.IsNullOrWhiteSpace(title) ? "unknown" : title.Trim().ToLowerInvariant();

    private static string FirstLineOrFallback(string tip, IntPtr hwnd)
    {
        string first = tip.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(first)) return first;

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return $"Tray Icon 0x{hwnd.ToInt64():X}";
        }
    }

    private static ImageSource? ConvertHIconSafe(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            var bmp = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
