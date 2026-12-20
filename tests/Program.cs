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
foreach (var (input, expected) in new[] { ("-2^2",-4d), ("2^-2",0.25), ("2^3^2",512d), ("(2+3)*4",20d) })
    Check(SimpleMathEvaluator.TryEvaluate(input, out var result) && result == expected, input);
foreach (var bad in new[] { "1/0", "1+", new string('-', 100000)+"1", new string('(', 10000) })
    Check(!SimpleMathEvaluator.TryEvaluate(bad, out _), "Invalid or excessive expression");
// Alternating vertical and horizontal strokes over a constant red field.
var stripes = new byte[64 * 48 * 4];
for (int i = 0; i < stripes.Length / 4; i++)
{
    stripes[i * 4] = (byte)((i % 4 < 2) ? 255 : 0);
    stripes[i * 4 + 1] = (byte)((i / 64 % 4 < 2) ? 255 : 0);
    stripes[i * 4 + 2] = 91;
}
DesktopBackdropCaptureService.Diffuse(stripes, new byte[stripes.Length], 64, 48, 5, 4);
Check(Enumerable.Range(0, 64 * 48).All(i => stripes[4*i+2] == 91 && stripes[4*i+3] == 255),
    "Blur preserves solid colors at edges and sets opaque alpha");
Check(Enumerable.Range(0, 64 * 48).Where(i => i % 64 is >= 15 and < 49 && i / 64 is >= 12 and < 36)
    .All(i => Math.Abs(stripes[4*i] - 128) <= 2 && Math.Abs(stripes[4*i+1] - 128) <= 2),
    "Backdrop suppresses sharp strokes on both axes");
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
            var appearance = new AppearanceConfig { TintStrength = strength, GlassStyle = GlassStyleMode.Solid };
            var solid = ThemeService.BuildPalette(appearance, dark ? Colors.White : Colors.Black, dark, forceHighContrast: false);
            Check(solid.UseReducedTransparency && solid.GlassTintBrush is LinearGradientBrush fill &&
                fill.GradientStops.All(stop => stop.Color.A == 255), $"Opaque solid, dark={dark}, tint={strength}");
            appearance.GlassStyle = GlassStyleMode.Clear;
            var contrast = ThemeService.BuildPalette(appearance, forceDarkMode: dark, forceHighContrast: true);
            Check(contrast.IsHighContrast && contrast.UseReducedTransparency && contrast.GlassEffectLayerOpacity == 0,
                $"High contrast skips glass, dark={dark}, tint={strength}");
        }

        var frame = new WriteableBitmap(1920, 384, 96, 96, PixelFormats.Bgr32, null);
        for (int i = 0; i < 100; i++)
        {
            double blur = i % 2 == 0 ? 0.25 : 1.5;
            bool dark = i % 3 == 0;
            foreach (double bend in new[] { 1.25, 0.0 })
            {
                if (!panel.EnableLiquidGlass(blur, bend, dark, 1.0)) throw new Exception("Enable glass");
                panel.UpdateLiquidBackdrop(frame, dark ? Colors.White : Colors.Black, dark, blur, 1.0);
                panel.Measure(bounds);
                panel.Arrange(new Rect(initial));
                if (panel.DesiredSize != initial || image.Effect is not LiquidGlassShaderEffect effect ||
                    effect.RefractionStrength != bend || image.Source != frame) throw new Exception("Glass transition");
            }
            panel.DisableLiquidGlass();
            panel.Measure(bounds);
            if (panel.DesiredSize != initial || image.Source != null || image.Effect != null ||
                host.Visibility != Visibility.Collapsed) throw new Exception("Solid transition");
        }
        Check(true, "100 Clear/Frosted/Solid cycles preserve layout and release backdrop");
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
        Check(!live.Behavior.HideWindowsTaskbar && !live.Behavior.LaunchAtStartup, "Safe defaults");
        foreach (var version in new[] { 1, 2 })
        {
            var json = $$"""{"SchemaVersion":{{version}},"PinnedApps":[{"TargetPath":"one.exe"},{"TargetPath":"one.exe","Arguments":"two"}]}""";
            Check(await service.RestoreSnapshotAsync(json) && live.PinnedApps.Count == 2 &&
                live.PinnedApps.All(p => p.Source == "user") && live.SchemaVersion == 3, $"Live v{version} migration");
        }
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
        service.NotifySettingChanged();
    }
    using var second = new SettingsService(dir.FullName);
    Check((await second.LoadAsync()).Appearance.IconSize == 57, "Shutdown flush and restart");
}
finally { dir.Delete(true); }
