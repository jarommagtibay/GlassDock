using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GlassDock.Views.Controls;
using System.IO;
using System.Runtime.InteropServices;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Services;
using GlassDock.Views;
using GlassDock.Widgets.Media;
using GlassDock.Widgets.Stacks;

int count = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine($"PASS {++count} {label}");
}
Check(Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>() == 976, "64-bit tray structure");
var (selfElev, selfIntegrity) = ElevationHelper.InspectProcessElevation((uint)Environment.ProcessId);
Check(!string.IsNullOrWhiteSpace(selfIntegrity) && selfIntegrity != "Unknown", $"Process elevation & integrity detection ({selfIntegrity}, elevated={selfElev})");
foreach (var (input, expected) in new[] { ("-2^2",-4d), ("2^-2",0.25), ("2^3^2",512d), ("(2+3)*4",20d) })
    Check(SimpleMathEvaluator.TryEvaluate(input, out var result) && result == expected, input);
foreach (var bad in new[] { "1/0", "1+", new string('-', 100000)+"1", new string('(', 10000) })
    Check(!SimpleMathEvaluator.TryEvaluate(bad, out _), "Invalid or excessive expression");
// Padded +40px native-resolution capture rect clamping & UV sub-rect mapping
var monitor = new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
var pill = new NativeMethods.RECT { Left = 660, Top = 988, Right = 1260, Bottom = 1068 };
var (padded, uvOff, uvScale) = DesktopBackdropCaptureService.ComputePaddedCaptureRect(pill, monitor, 40);
Check(padded.Left == 620 && padded.Top == 948 && padded.Right == 1300 && padded.Bottom == 1080,
    "Padded capture adds 40px around pill and clamps bottom to monitor edge");
Check(Math.Abs(uvOff.X - (40.0 / 680.0)) < 0.001 && Math.Abs(uvScale.Width - (600.0 / 680.0)) < 0.001 &&
      Math.Abs(uvOff.Y - (40.0 / 132.0)) < 0.001 && Math.Abs(uvScale.Height - (80.0 / 132.0)) < 0.001,
    "Pill UV offset and scale map accurately inside padded backdrop texture");
Check(Path.IsPathFullyQualified(NativeMethods.DownloadsPath), "Windows Downloads folder resolves");
var downloads = Directory.CreateTempSubdirectory("GlassDockDownloads-");
try
{
    var now = DateTime.UtcNow;
    foreach (var name in new[] { "old.exe", "new.pdf", "pending.crdownload", "test.PART", "hidden.txt" })
        File.WriteAllText(Path.Combine(downloads.FullName, name), "test");
    downloads.CreateSubdirectory("folder");
    File.SetAttributes(Path.Combine(downloads.FullName, "hidden.txt"), FileAttributes.Hidden);
    File.SetCreationTimeUtc(Path.Combine(downloads.FullName, "old.exe"), now.AddDays(-3));
    File.SetLastWriteTimeUtc(Path.Combine(downloads.FullName, "new.pdf"), now.AddYears(-1));
    Check(DownloadsStackPopup.RecentFiles(downloads.FullName).Select(f => f.Name)
        .SequenceEqual(new[] { "new.pdf", "old.exe" }), "Newest file first despite older modification date, omit partials, folders and hidden files");
    for (int i = 0; i < 12; i++) File.WriteAllText(Path.Combine(downloads.FullName, $"item{i}.txt"), "");
    Check(DownloadsStackPopup.RecentFiles(downloads.FullName).Length == 9, "Limit Downloads to nine files");
}
finally { downloads.Delete(true); }

Exception layoutFailure = null;
var thread = new Thread(() =>
{
    try
    {
        _ = new Application();
        Application.Current.Resources["GlassIconFontFamily"] = new FontFamily("Segoe Fluent Icons");
        using (var media = new MediaWidget(new DockConfig()))
        {
            var view = media.CreatePopup();
            double MeasureHeight(bool active, int duration)
            {
                media.UpdatePlaybackLayout(active, TimeSpan.FromSeconds(duration));
                view.Measure(new Size(288, double.PositiveInfinity));
                return view.DesiredSize.Height;
            }
            var idle = MeasureHeight(false, 0);
            var stream = MeasureHeight(true, 0);
            var track = MeasureHeight(true, 240);
            Check(idle <= 60 && stream > idle && track > stream && track <= 135 &&
                MeasureHeight(false, 0) == idle, $"Compact media idle/stream/track heights {idle}/{stream}/{track}");
            media.OnPopupClosed();
        }
        Check(LiquidGlassShaderEffect.IsSupported, "Compile Clear shader");
        var resources = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/GlassDock;component/Views/Controls/GlassPanel.xaml")
        };
        var panel = new GlassPanel
        {
            Style = (Style)resources[typeof(GlassPanel)],
            Content = new Border { Width = 412, Height = 68 }
        };
        var bounds = new Size(1536, 864);
        panel.Measure(bounds);
        var initial = panel.DesiredSize;
        panel.Arrange(new Rect(initial));
        panel.BackdropImageSource = new WriteableBitmap(1024, 1024, 96, 96, PixelFormats.Bgr32, null);
        panel.InvalidateMeasure();
        panel.Measure(bounds);
        Check(panel.DesiredSize == initial, "Album art backdrop cannot enlarge a popup");
        panel.BackdropImageSource = null;
        var host = (Grid)panel.Template.FindName("PART_LiquidClipHost", panel);
        var image = (Image)panel.Template.FindName("PART_LiquidBackdropImage", panel);
        host.Visibility = Visibility.Visible;
        foreach (var width in new[] { 86, 280, 1920 })
        {
            image.Source = new WriteableBitmap(width, width / 5, 96, 96, PixelFormats.Bgr32, null);
            panel.InvalidateMeasure();
            host.InvalidateMeasure();
            ((Grid)host.Parent).InvalidateMeasure();
            panel.Measure(bounds);
            Check(panel.DesiredSize == initial && initial == new Size(412, 68),
                $"Backdrop {width}px leaves dock size unchanged ({panel.DesiredSize})");
            panel.Arrange(new Rect(initial));
        }
        foreach (bool dark in new[] { false, true })
        foreach (double strength in new[] { 0.5, 1.5 })
        {
            var appearance = new AppearanceConfig { TintStrength = strength, GlassStyle = GlassStyleMode.LiquidGlass };
            var fallback = ThemeService.BuildPalette(appearance, dark ? Colors.White : Colors.Black, dark, forceQuality: GlassQuality.Low, forceHighContrast: false);
            Check(fallback.UseReducedTransparency && fallback.GlassTintBrush is LinearGradientBrush fill &&
                fill.GradientStops.All(stop => stop.Color.A > 0), $"Clear tinted fallback, dark={dark}, tint={strength}");
            var contrast = ThemeService.BuildPalette(appearance, forceDarkMode: dark, forceHighContrast: true);
            Check(contrast.IsHighContrast && contrast.UseReducedTransparency && contrast.GlassEffectLayerOpacity == 0,
                $"High contrast skips glass, dark={dark}, tint={strength}");
        }

        var frame = new WriteableBitmap(680, 148, 96, 96, PixelFormats.Bgr32, null);
        var frostedHost = (Grid)panel.Template.FindName("PART_FrostedLayers", panel);
        var shaderHost = (Grid)panel.Template.FindName("PART_LiquidShaderHost", panel);
        for (int i = 0; i < 100; i++)
        {
            bool dark = i % 3 == 0;
            var cfg = new AppearanceConfig
            {
                GlassFrost = i % 2 == 0 ? 0.0 : 6.0,
                GlassTransparency = 0.12,
                LiquidRefraction = 1.15,
                LiquidEdgeThickness = 0.45,
                LiquidHighlight = 1.0
            };
            var backdropFrame = new LiquidBackdropFrame(frame, dark ? Colors.White : Colors.Black,
                new Point(40.0 / 680.0, 40.0 / 148.0), new Size(600.0 / 680.0, 68.0 / 148.0), new Size(680, 148));
            if (!panel.EnableLiquidGlass(cfg, dark)) throw new Exception("Enable Liquid Glass");
            panel.UpdateLiquidBackdrop(backdropFrame, cfg, dark);
            panel.Measure(bounds);
            panel.Arrange(new Rect(initial));
            if (panel.DesiredSize != initial || shaderHost.Effect is not LiquidGlassShaderEffect effect ||
                effect.RefractionStrength != cfg.LiquidRefraction || image.Source != frame ||
                frostedHost.Visibility != Visibility.Collapsed) throw new Exception("Liquid Glass active state mismatch");

            panel.DisableLiquidGlass();
            panel.Measure(bounds);
            if (panel.DesiredSize != initial || image.Source != null || shaderHost.Effect != null ||
                host.Visibility != Visibility.Collapsed || frostedHost.Visibility != Visibility.Visible)
                throw new Exception("Fallback transition mismatch");
        }
        Check(true, "100 Liquid Glass/fallback cycles hide frosted layers, preserve layout, and release backdrop");

        // Step 1 Neutral Glassmorphism check: over a pure neutral gray (#808080) wallpaper,
        // the rendered dock glass average RGB must stay strictly neutral (R, G, B within 3 levels of each other).
        var neutralCfg = new AppearanceConfig();
        byte[] grayPixels = new byte[412 * 68 * 4];
        for (int p = 0; p < grayPixels.Length; p += 4)
        {
            grayPixels[p] = 0x80; grayPixels[p + 1] = 0x80; grayPixels[p + 2] = 0x80; grayPixels[p + 3] = 0xFF;
        }
        var grayBmp = BitmapSource.Create(412, 68, 96, 96, PixelFormats.Bgr32, null, grayPixels, 412 * 4);
        grayBmp.Freeze();
        var neutralPalette = ThemeService.BuildPalette(neutralCfg, forceDarkMode: true, forceQuality: GlassQuality.High);
        ThemeService.ApplyToResources(panel.Resources, neutralPalette);
        panel.Content = new Border { Width = 412, Height = 68, Background = Brushes.Transparent };
        panel.EnableLiquidGlass(neutralCfg, isDarkMode: true);
        panel.UpdateLiquidBackdrop(new LiquidBackdropFrame(grayBmp, Color.FromRgb(0x80, 0x80, 0x80), new Point(0, 0), new Size(1, 1), new Size(412, 68)), neutralCfg, true);
        panel.Measure(bounds);
        panel.Arrange(new Rect(new Size(412, 68)));
        panel.UpdateLayout();
        var rtb = new RenderTargetBitmap(412, 68, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(panel);
        byte[] outPx = new byte[412 * 68 * 4];
        rtb.CopyPixels(outPx, 412 * 4, 0);
        long sR = 0, sG = 0, sB = 0, sN = 0;
        for (int y = 12; y < 56; y++)
        for (int x = 30; x < 382; x++)
        {
            int k = (y * 412 + x) * 4;
            sB += outPx[k]; sG += outPx[k + 1]; sR += outPx[k + 2]; sN++;
        }
        int avgR = (int)(sR / sN), avgG = (int)(sG / sN), avgB = (int)(sB / sN);
        int maxDelta = Math.Max(Math.Abs(avgR - avgG), Math.Max(Math.Abs(avgG - avgB), Math.Abs(avgR - avgB)));
        Check(maxDelta <= 3, $"Neutral gray wallpaper check: avg RGB=({avgR},{avgG},{avgB}), maxDelta={maxDelta} <= 3");
        panel.DisableLiquidGlass();

        // Step 1: Verify running dots follow dock-axis neighbor offset across Bottom, Left, and Right without lift/scale
        foreach (var edge in new[] { DockPosition.Bottom, DockPosition.Left, DockPosition.Right })
        {
            using var anim = new DockAnimationController();
            anim.Configure(48, 1.6, 6, edge);
            var slots = Enumerable.Range(0, 3).Select(_ => (
                Key: new object(),
                El: new Border { Width = 48, Height = 56 },
                Scale: new ScaleTransform(1, 1),
                IconTx: new TranslateTransform(0, 0),
                DotTx: new TranslateTransform(0, 0)
            )).ToArray();
            foreach (var s in slots) anim.RegisterSlot(s.Key, s.El, s.Scale, s.IconTx, s.DotTx);
            anim.TestApplyPointerImmediate(24, [24, 78, 132]);
            bool vertical = edge != DockPosition.Bottom;
            foreach (var s in slots)
            {
                if (vertical)
                {
                    if (Math.Abs(s.DotTx.Y - s.IconTx.Y) > 0.001 || Math.Abs(s.DotTx.X) > 0.001)
                        throw new Exception($"Dot vertical offset mismatch on {edge}");
                }
                else
                {
                    if (Math.Abs(s.DotTx.X - s.IconTx.X) > 0.001 || Math.Abs(s.DotTx.Y) > 0.001)
                        throw new Exception($"Dot horizontal offset mismatch on {edge}");
                }
            }
            if (Math.Abs(vertical ? slots[2].DotTx.Y : slots[2].DotTx.X) < 0.5)
                throw new Exception($"Expected non-zero neighbor offset on {edge}");
            anim.TestResetImmediate();
            if (slots.Any(s => s.DotTx.X != 0 || s.DotTx.Y != 0))
                throw new Exception($"Dot transform did not reset to zero on {edge}");
        }
        Check(true, "Running dots follow icon neighbor offset on Bottom/Left/Right without lift and reset at idle");
    }
    catch (Exception ex) { layoutFailure = ex; }
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();
if (layoutFailure != null) throw layoutFailure;

var dir = Directory.CreateTempSubdirectory("GlassDockTests-");
try
{
    using (var service = new SettingsService(dir.FullName))
    {
        var live = await service.LoadAsync();
        Check(live.Behavior.HideWindowsTaskbar && live.Behavior.ReserveScreenSpace &&
            live.Behavior.LaunchAtStartup && live.Behavior.ShowAllRunningApps &&
            live.Appearance.ShowInScreenshots &&
            live.EnabledWidgets.Contains("clock") && live.EnabledWidgets.Contains("quicksettings"),
            "Taskbar replacement first-run defaults");
        foreach (var version in new[] { 1, 2, 3, 4, 5 })
        {
            var json = $$"""{"SchemaVersion":{{version}},"Appearance":{"GlassStyle":"Frosted","GlassQuality":"Low","ReducedTransparency":true,"UniformIconPlates":true},"PinnedApps":[{"TargetPath":"one.exe"},{"TargetPath":"one.exe","Arguments":"two"}]}""";
            Check(await service.RestoreSnapshotAsync(json) && live.PinnedApps.Count == 2 &&
                live.PinnedApps.All(p => p.Source == "user") && live.SchemaVersion == 6 &&
                live.Appearance.GlassStyle == GlassStyleMode.LiquidGlass && !live.Appearance.ReducedTransparency &&
                live.Behavior.ReservedSpaceMode == ReservedSpaceMode.MatchWindowsTaskbar && live.Behavior.AutoFitIconSize,
                $"Live v{version} migration to v6 taskbar-matched LiquidGlass");
        }
        var solidJson = """{"SchemaVersion":3,"Appearance":{"GlassStyle":"Solid"},"PinnedApps":[]}""";
        Check(await service.RestoreSnapshotAsync(solidJson) && live.SchemaVersion == 6 &&
            live.Appearance.GlassStyle == GlassStyleMode.LiquidGlass, "Legacy Solid migrates to v6 LiquidGlass");
        var restoreTwoPins = """{"SchemaVersion":3,"PinnedApps":[{"TargetPath":"one.exe"},{"TargetPath":"one.exe","Arguments":"two"}]}""";
        Check(await service.RestoreSnapshotAsync(restoreTwoPins), "Restore two pins before reset test");
        var before = service.SerializeSnapshot();
        foreach (var invalid in new[] { "{}", "null", "{", """{"SchemaVersion":99,"PinnedApps":[]}""", """{"PinnedApps":[null]}""" })
            Check(!await service.RestoreSnapshotAsync(invalid) && before == service.SerializeSnapshot(), "Import rejection");
        await service.ResetToDefaultsAsync();
        Check(ReferenceEquals(live, service.Current) && live.PinnedApps.Count == 0, "Live reset");
        Check(File.ReadAllText(service.BackupFilePath) == before, "Reset preserves previous pins");
        File.WriteAllText(service.ConfigFilePath, "{");
        await service.LoadAsync();
        Check(service.WasRecoveredFromCorruption && live.PinnedApps.Count == 2 &&
            File.ReadAllText(service.BackupFilePath) == before, "Recovery preserves valid backup");
        live.Appearance.IconSize = 999;
        service.NotifySettingChanged();
        Check(live.Appearance.IconSize == 72, "Range validation");
        var pending = Enumerable.Range(32, 20).Select(i =>
        {
            live.Appearance.IconSize = i;
            return service.SaveImmediateAsync();
        }).ToArray();
        await Task.WhenAll(pending);
        Check(File.ReadAllText(service.ConfigFilePath) == service.SerializeSnapshot(), "Queued snapshots");
        live.Appearance.IconSize = 57;
        live.SettingsWindow.Left = 240;
        live.SettingsWindow.Top = 120;
        live.SettingsWindow.Width = 900;
        live.SettingsWindow.Height = 640;
        live.SettingsWindow.LastPage = "Dock";
        service.NotifySettingChanged();
    }
    using var second = new SettingsService(dir.FullName);
    var reloaded = await second.LoadAsync();
    Check(reloaded.Appearance.IconSize == 57 && reloaded.SettingsWindow.LastPage == "Dock" &&
        reloaded.SettingsWindow.Width == 900 && reloaded.SettingsWindow.Left == 240,
        "Shutdown flush persists Settings window bounds and last page");

    var primaryMon = new[] { new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 } };
    var validBounds = SettingsService.ValidateSettingsWindowBounds(reloaded.SettingsWindow, primaryMon, 1.0, 1.0);
    Check(validBounds.UseSavedPosition && validBounds.Left == 240 && validBounds.Width == 900,
        "Saved Settings bounds accepted when on connected monitor");
    var offscreen = new SettingsWindowConfig { Left = 3400, Top = 200, Width = 832, Height = 586 };
    var fallbackBounds = SettingsService.ValidateSettingsWindowBounds(offscreen, primaryMon, 1.0, 1.0);
    Check(!fallbackBounds.UseSavedPosition && fallbackBounds.Width == 832,
        "Disconnected monitor Settings bounds fall back to centered screen");
    Check(SettingsWindow.SearchSettings("taskbar").Any(m => m.PageKey == "Dock") &&
        SettingsWindow.SearchSettings("refraction").Any(m => m.PageKey == "Look") &&
        SettingsWindow.SearchSettings("performance").Any(m => m.PageKey == "Dock") &&
        SettingsWindow.SearchSettings("tray").Any(m => m.PageKey == "Dock") &&
        SettingsWindow.SearchSettings("quit").Any(m => m.PageKey == "About"),
        "Cross-page Settings sidebar search finds matches across pages");

    Check(reloaded.Appearance.Performance == PerformanceMode.Auto && !reloaded.Behavior.ShowTrayButton,
        "Performance defaults to Auto and System Tray popup defaults OFF");

    using var iconCache = new IconCacheService();
    var trayResult = await SystemTrayEnumerationService.EnumerateAsync(iconCache);
    Check(trayResult.MethodUsed is "ToolbarWindow32" or "UIAutomation" or "Unavailable",
        $"System tray probe completed cleanly (method={trayResult.MethodUsed}, count={trayResult.Items.Count})");

    using var suspendMon = new SuspendMonitorService(System.Windows.Threading.Dispatcher.CurrentDispatcher);
    suspendMon.EvaluateNow();
    Check(true, $"SuspendMonitorService evaluated cleanly (suspended={suspendMon.IsSuspended})");

    foreach (double resDip in new[] { 48.0, 60.0, 80.0, 120.0 })
    {
        var fit = TaskbarHelper.ComputeAutoFitMetrics(resDip, 12.0);
        Check(fit.IconSizeDip is >= 28.0 and <= 56.0 && fit.ExpectedTotalThicknessDip <= resDip + 0.01,
            $"Auto-fit at {resDip} DIPs: icon={fit.IconSizeDip}, total={fit.ExpectedTotalThicknessDip} <= {resDip}");
    }
    var mon150 = new MonitorDescriptor(IntPtr.Zero, true, new NativeMethods.RECT { Right = 2560, Bottom = 1440 }, new NativeMethods.RECT { Right = 2560, Bottom = 1368 }, "DISPLAY1", 1.5);
    Check(TaskbarHelper.ResolveNativeTaskbarThicknessPx(mon150, []) == 72,
        "48-DIP fallback scales cleanly to 72px at 150% DPI");
    var savedMetric = new[] { new MonitorTaskbarMetric { MonitorKey = "DISPLAY1", ThicknessPx = 48, DpiScale = 1.0, Edge = DockPosition.Bottom } };
    Check(TaskbarHelper.ResolveNativeTaskbarThicknessPx(mon150, savedMetric) == 72,
        "Saved per-monitor taskbar thickness rescales cleanly across DPI change");

    var selModel = new DockItemModel { Id = "test", Name = "Test" };
    Check(!selModel.IsSelected, "Unselected dock item has no selection plate");
    selModel.IsPressed = true;
    Check(selModel.IsSelected, "Pressed dock item activates selection plate");
    selModel.IsPressed = false;
    selModel.IsLaunching = true;
    Check(selModel.IsSelected, "Launching dock item keeps selection plate active until focused");
    selModel.IsLaunching = false;
    Check(!selModel.IsSelected, "Selection plate clears cleanly once idle");

    var barItem = new TrayIconItem { Key = "onedrive", Title = "OneDrive", IsVisibleInWindowsBar = true };
    var ovItem = new TrayIconItem { Key = "steam", Title = "Steam", IsVisibleInWindowsBar = false, IsElevated = true };
    var trayPrefs = new List<TrayIconPreference> { new() { Key = "onedrive", Name = "OneDrive", Visibility = TrayIconVisibility.Hide } };
    Check(SystemTrayEnumerationService.ResolveVisibility(barItem, []) == TrayIconVisibility.ShowInBar
        && SystemTrayEnumerationService.ResolveVisibility(ovItem, []) == TrayIconVisibility.KeepInFlyout
        && SystemTrayEnumerationService.ResolveVisibility(barItem, trayPrefs) == TrayIconVisibility.Hide,
        "Tray visibility resolves defaults and per-icon Settings overrides");
    Check(ovItem.DisplayTooltip.Contains("Runs as administrator") && ovItem.DisplayOpacity < 1.0,
        "Elevated tray icon renders dimmed with administrator tooltip");
    Check(SettingsWindow.SearchSettings("flyout").Any(m => m.PageKey == "Tray"),
        "Settings sidebar search resolves new Tray page");
}
finally { dir.Delete(true); }
