using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Views;

/// <summary>
/// Debug-only visual verification gallery showcasing the Liquid Glass Dock,
/// Widget Popup, Tooltip, Buttons, Sliders, Toggles, and List Rows on both
/// Dark and Light colorful wallpapers.
/// </summary>
public partial class StyleGalleryWindow : Window
{
    private readonly AppearanceConfig _baseAppearance;
    private bool _isDarkMode = true;

    public StyleGalleryWindow(AppearanceConfig? appearance = null)
    {
        _baseAppearance = appearance ?? new AppearanceConfig();
        InitializeComponent();
        BuildDockPreviewIcons();
        ApplyGalleryMode(isDark: true);
    }

    public void ApplyGalleryMode(bool isDark)
    {
        _isDarkMode = isDark;

        Color wallpaperSample;
        if (isDark)
        {
            // Deep twilight aurora dark wallpaper
            WallpaperBase.Background = new LinearGradientBrush(
                Color.FromRgb(0x0B, 0x10, 0x22),
                Color.FromRgb(0x16, 0x0E, 0x29),
                new Point(0, 0),
                new Point(1, 1));
            Orb1.Fill = CreateRadial(Color.FromRgb(0x25, 0x63, 0xEB));
            Orb2.Fill = CreateRadial(Color.FromRgb(0x93, 0x33, 0xEA));
            Orb3.Fill = CreateRadial(Color.FromRgb(0x0D, 0x94, 0x88));
            wallpaperSample = Color.FromRgb(0x14, 0x24, 0x38);
            ModeSubtitleText.Text = " · Dark Liquid Glass on Dark Wallpaper";
            DarkModeBtn.Style = (Style)Application.Current.Resources["GlassPrimaryButtonStyle"];
            LightModeBtn.Style = (Style)Application.Current.Resources["GlassSecondaryButtonStyle"];
        }
        else
        {
            // Bright airy coastal sky & pastel light wallpaper
            WallpaperBase.Background = new LinearGradientBrush(
                Color.FromRgb(0xDC, 0xEC, 0xFF),
                Color.FromRgb(0xF9, 0xE6, 0xF5),
                new Point(0, 0),
                new Point(1, 1));
            Orb1.Fill = CreateRadial(Color.FromRgb(0x60, 0xA5, 0xFA));
            Orb2.Fill = CreateRadial(Color.FromRgb(0xFB, 0x92, 0x3C));
            Orb3.Fill = CreateRadial(Color.FromRgb(0x34, 0xD3, 0x99));
            wallpaperSample = Color.FromRgb(0xC8, 0xE4, 0xF0);
            ModeSubtitleText.Text = " · Light Liquid Glass on Light Wallpaper";
            LightModeBtn.Style = (Style)Application.Current.Resources["GlassPrimaryButtonStyle"];
            DarkModeBtn.Style = (Style)Application.Current.Resources["GlassSecondaryButtonStyle"];
        }

        // Apply complete Medium (faux liquid glass) palette so the translucent layers blend live against the gallery wallpaper
        var palette = ThemeService.BuildPalette(
            _baseAppearance,
            wallpaperColor: wallpaperSample,
            forceDarkMode: isDark,
            forceQuality: GlassQuality.Medium,
            forceHighContrast: false);

        ThemeService.ApplyToResources(GalleryRoot.Resources, palette);
    }

    private void BuildDockPreviewIcons()
    {
        DockPreviewRow.Children.Clear();

        (string Glyph, Color Hue, bool Running, int Badge)[] apps =
        [
            ("\uE8B7", Color.FromRgb(0x38, 0xBD, 0xF8), true, 0),   // Files
            ("\uE774", Color.FromRgb(0x0A, 0x84, 0xFF), true, 3),   // Browser (with red badge)
            ("\uE756", Color.FromRgb(0x30, 0xD1, 0x58), true, 0),   // Terminal
            ("\uE70F", Color.FromRgb(0xFF, 0x9F, 0x0A), false, 0),  // Notes
            ("\uE8EF", Color.FromRgb(0xBF, 0x5A, 0xF2), false, 0)   // Calc
        ];

        foreach (var app in apps)
        {
            DockPreviewRow.Children.Add(CreateDockSlot(app.Glyph, app.Hue, app.Running, app.Badge));
        }

        // 1px vertical separator (60% height, 6px margin)
        var sep = new Border
        {
            Width = 1,
            Height = 38,
            Margin = new Thickness(6, 0, 6, 6),
            VerticalAlignment = VerticalAlignment.Center
        };
        sep.SetResourceReference(Border.BackgroundProperty, "SeparatorBrush");
        DockPreviewRow.Children.Add(sep);

        // Mini Clock, Media, Weather, Downloads, Recycle Bin
        DockPreviewRow.Children.Add(CreateDockSlot("\uE823", Color.FromRgb(0x0A, 0x84, 0xFF), false, 0));
        DockPreviewRow.Children.Add(CreateDockSlot("\uEC4F", Color.FromRgb(0x30, 0xD1, 0x58), true, 0));
        DockPreviewRow.Children.Add(CreateDockSlot("\uE753", Color.FromRgb(0x38, 0xBD, 0xF8), false, 0));
        DockPreviewRow.Children.Add(CreateDockSlot("\uE896", Color.FromRgb(0x5E, 0x5C, 0xE6), false, 0));
        DockPreviewRow.Children.Add(CreateDockSlot("\uE74D", Color.FromRgb(0x94, 0xA3, 0xB8), false, 0));
    }

    private static Grid CreateDockSlot(string glyph, Color hue, bool isRunning, int badgeCount)
    {
        var slot = new Grid { Margin = new Thickness(3, 0, 3, 0) };

        var plate = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                FontSize = 22,
                Foreground = new SolidColorBrush(hue),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        plate.SetResourceReference(Border.BackgroundProperty, "IconPlateFillBrush");
        plate.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");
        slot.Children.Add(plate);

        if (badgeCount > 0)
        {
            var badge = new Border
            {
                MinWidth = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4, 0, 4, 0),
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -3, -3, 0),
                Child = new TextBlock
                {
                    Text = badgeCount.ToString(),
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            slot.Children.Add(badge);
        }

        if (isRunning)
        {
            var dotHost = new Grid
            {
                Width = 12,
                Height = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, -2)
            };
            var glow = new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = new RadialGradientBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF))
            };
            var dot = new Ellipse { Width = 4, Height = 4 };
            dot.SetResourceReference(Shape.FillProperty, "RunningDotBrush");
            dotHost.Children.Add(glow);
            dotHost.Children.Add(dot);
            slot.Children.Add(dotHost);
        }

        return slot;
    }

    public void SaveRenderedSnapshot(string outputPath)
    {
        UpdateLayout();
        int w = Math.Max(1, (int)Math.Round(GalleryRoot.ActualWidth));
        int h = Math.Max(1, (int)Math.Round(GalleryRoot.ActualHeight));

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(GalleryRoot);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(outputPath)!);
        using var fs = File.Create(outputPath);
        encoder.Save(fs);
    }

    private static RadialGradientBrush CreateRadial(Color c)
    {
        var b = new RadialGradientBrush(c, Color.FromArgb(0x00, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private void OnSwitchDarkClick(object sender, RoutedEventArgs e) => ApplyGalleryMode(isDark: true);

    private void OnSwitchLightClick(object sender, RoutedEventArgs e) => ApplyGalleryMode(isDark: false);
}
