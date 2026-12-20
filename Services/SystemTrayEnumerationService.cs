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

namespace GlassDock.Services;

public sealed class TrayIconItem
{
    public string Title { get; init; } = string.Empty;
    public string Tooltip { get; init; } = string.Empty;
    public ImageSource? Icon { get; init; }
    public IntPtr OwnerHwnd { get; init; }
    public uint Uid { get; init; }
    public uint CallbackMessage { get; init; }
    public bool IsElevated { get; init; }
    public AutomationElement? UiaElement { get; init; }
    public string SourceMethod { get; init; } = string.Empty;
}

public sealed record TrayEnumerationResult(
    string MethodUsed,
    IReadOnlyList<TrayIconItem> Items,
    string DiagnosticNote,
    AutomationElement? OverflowChevron);

/// <summary>
/// Best-effort system tray icon reader:
/// 1) Legacy shell ToolbarWindow32 (Shell_TrayWnd + NotifyIconOverflowWindow) via TB_GETBUTTON + ReadProcessMemory.
/// 2) Windows 11 XAML tray fallback via UI Automation (NotifyItemIcon elements + InvokePattern).
/// 3) Honest unavailable result when neither is accessible on the current Windows build.
/// Only invoked on demand while the Tray popup is open — zero background polling.
/// </summary>
public static class SystemTrayEnumerationService
{
    private const byte TBSTATE_HIDDEN = 0x08;

    public static Task<TrayEnumerationResult> EnumerateAsync(IconCacheService iconCache) =>
        Task.Run(() => EnumerateSync(iconCache));

    private static TrayEnumerationResult EnumerateSync(IconCacheService iconCache)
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
                    "Read from Shell_TrayWnd / NotifyIconOverflowWindow via TB_GETBUTTON.",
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
            var (uiaItems, chevron) = TryEnumerateWindows11Uia(iconCache);
            if (uiaItems.Count > 0)
            {
                return new TrayEnumerationResult(
                    "UIAutomation",
                    uiaItems,
                    "Read via UI Automation on Windows 11 XAML tray. Hidden overflow icons only populate while the Windows overflow flyout is open.",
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

        // Method 3: Honest unavailable state (never fake icons)
        return new TrayEnumerationResult(
            "Unavailable",
            [],
            "Tray icons aren't available on this Windows build. Turn off 'Hide Windows taskbar' in Settings > Dock to use the native tray.",
            null);
    }

    private static List<TrayIconItem> TryEnumerateToolbarWindow32()
    {
        var results = new List<TrayIconItem>();
        var toolbars = new List<IntPtr>();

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
                if (tb != IntPtr.Zero) toolbars.Add(tb);
            }
        }

        IntPtr overflowWnd = NativeMethods.FindWindow("NotifyIconOverflowWindow", null);
        if (overflowWnd != IntPtr.Zero)
        {
            IntPtr ovTb = NativeMethods.FindWindowEx(overflowWnd, IntPtr.Zero, "ToolbarWindow32", null);
            if (ovTb != IntPtr.Zero) toolbars.Add(ovTb);
        }

        foreach (IntPtr tbHwnd in toolbars)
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
                        Title = title,
                        Tooltip = tip,
                        Icon = icon,
                        OwnerHwnd = td.hwnd,
                        Uid = td.uID,
                        CallbackMessage = td.uCallbackMessage,
                        IsElevated = isElevated,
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

    private static (List<TrayIconItem> Items, AutomationElement? Chevron) TryEnumerateWindows11Uia(IconCacheService iconCache)
    {
        var items = new List<TrayIconItem>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AutomationElement? chevron = null;

        var notifyCond = new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon");

        IntPtr trayWnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (trayWnd != IntPtr.Zero)
        {
            var root = AutomationElement.FromHandle(trayWnd);
            if (root is not null)
            {
                var found = root.FindAll(TreeScope.Descendants, notifyCond);
                AppendUiaItems(found, items, seenNames, iconCache);

                // Find "Show Hidden Icons" chevron if present
                var sysCond = new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon");
                var sysButtons = root.FindAll(TreeScope.Descendants, sysCond);
                foreach (AutomationElement el in sysButtons)
                {
                    try
                    {
                        string name = el.Current.Name ?? string.Empty;
                        if (name.Contains("Hidden Icons", StringComparison.OrdinalIgnoreCase))
                        {
                            chevron = el;
                            break;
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
                AppendUiaItems(ovFound, items, seenNames, iconCache);
            }
        }

        return (items, chevron);
    }

    private static void AppendUiaItems(
        AutomationElementCollection found,
        List<TrayIconItem> items,
        HashSet<string> seenNames,
        IconCacheService iconCache)
    {
        var runningExes = SnapshotRunningProcessPaths();

        foreach (AutomationElement el in found)
        {
            try
            {
                string rawName = (el.Current.Name ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(rawName)) continue;

                string title = rawName.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? rawName;
                if (string.IsNullOrWhiteSpace(title) || !seenNames.Add(title)) continue;

                ImageSource? icon = TryMatchRunningAppIcon(title, runningExes, iconCache);

                items.Add(new TrayIconItem
                {
                    Title = title,
                    Tooltip = rawName.Replace("\r\n", " — ").Replace("\n", " — "),
                    Icon = icon,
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

    private static List<(string Name, string ExePath)> SnapshotRunningProcessPaths()
    {
        var list = new List<(string Name, string ExePath)>();
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string procName = p.ProcessName;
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
                                list.Add((procName, path));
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

    private static ImageSource? TryMatchRunningAppIcon(
        string trayTitle,
        List<(string Name, string ExePath)> runningExes,
        IconCacheService iconCache)
    {
        try
        {
            string firstToken = trayTitle.Split([' ', '-', '—', ':'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? trayTitle;
            if (firstToken.Length < 3) return null;

            foreach (var (procName, exePath) in runningExes)
            {
                if (procName.Equals(firstToken, StringComparison.OrdinalIgnoreCase)
                    || trayTitle.Contains(procName, StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileNameWithoutExtension(exePath).Equals(firstToken, StringComparison.OrdinalIgnoreCase))
                {
                    return iconCache.GetItemIconAsync(Models.DockItemType.ClassicApp, exePath, null, null, trayTitle, 48).GetAwaiter().GetResult();
                }
            }
        }
        catch { }
        return null;
    }

    public static void ForwardLeftClick(TrayIconItem item)
    {
        try
        {
            if (item.SourceMethod == "ToolbarWindow32" && item.OwnerHwnd != IntPtr.Zero && item.CallbackMessage != 0)
            {
                if (item.IsElevated && !ElevationHelper.IsCurrentProcessElevated)
                {
                    SettingsService.ShowQuietToast($"{item.Title} runs as administrator, so GlassDock can't click its tray icon.");
                    return;
                }

                NativeMethods.SetForegroundWindow(item.OwnerHwnd);
                bool ok = NativeMethods.PostMessage(item.OwnerHwnd, item.CallbackMessage, new IntPtr(item.Uid), new IntPtr(NativeMethods.WM_LBUTTONUP));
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
            if (item.SourceMethod == "ToolbarWindow32" && item.OwnerHwnd != IntPtr.Zero && item.CallbackMessage != 0)
            {
                if (item.IsElevated && !ElevationHelper.IsCurrentProcessElevated)
                {
                    SettingsService.ShowQuietToast($"{item.Title} runs as administrator, so GlassDock can't open its tray menu.");
                    return;
                }

                NativeMethods.SetForegroundWindow(item.OwnerHwnd);
                bool ok1 = NativeMethods.PostMessage(item.OwnerHwnd, item.CallbackMessage, new IntPtr(item.Uid), new IntPtr(NativeMethods.WM_RBUTTONUP));
                bool ok2 = NativeMethods.PostMessage(item.OwnerHwnd, item.CallbackMessage, new IntPtr(item.Uid), new IntPtr(NativeMethods.WM_CONTEXTMENU));
                Logger.Info($"Tray RightClick '{item.Title}' (hwnd=0x{item.OwnerHwnd.ToInt64():X}): rbtn={ok1}, ctx={ok2}, win32Err={Marshal.GetLastWin32Error()}");
                return;
            }

            if (item.UiaElement is not null)
            {
                // UIA on Windows 11 XAML tray only exposes InvokePattern (left-click); inform honestly.
                SettingsService.ShowQuietToast($"Right-click menus aren't exposed by Windows 11's XAML tray for {item.Title}; left-click activates it.");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Tray RightClick '{item.Title}' failed: {ex.Message}");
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
