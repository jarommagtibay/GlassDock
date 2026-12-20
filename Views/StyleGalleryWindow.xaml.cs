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
    private bool _syncingSliders;
    private BitmapSource? _wallpaperSnapshot;
    private Color _wallpaperSampleColor = Color.FromRgb(0x14, 0x24, 0x38);

    public StyleGalleryWindow(AppearanceConfig? appearance = null)
    {
        _baseAppearance = appearance ?? new AppearanceConfig();
        InitializeComponent();
        SyncSlidersFromAppearance();
        BuildDockPreviewIcons();
        Loaded += (_, _) => ApplyGalleryMode(isDark: true);
        SizeChanged += (_, _) => { if (IsLoaded) RefreshWallpaperRefraction(); };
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

        _wallpaperSampleColor = wallpaperSample;

        var palette = ThemeService.BuildPalette(
            _baseAppearance,
            wallpaperColor: wallpaperSample,
            forceDarkMode: isDark,
            forceQuality: GlassQuality.High,
            forceHighContrast: false);

        ThemeService.ApplyToResources(GalleryRoot.Resources, palette);
        Dispatcher.BeginInvoke(RefreshWallpaperRefraction, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SyncSlidersFromAppearance()
    {
        _syncingSliders = true;
        try
        {
            RefractionSlider.Value = _baseAppearance.LiquidRefraction;
            EdgeSlider.Value = _baseAppearance.LiquidEdgeThickness;
            ClaritySlider.Value = _baseAppearance.LiquidClarity;
            TintSlider.Value = _baseAppearance.LiquidTint;
            HighlightSlider.Value = _baseAppearance.LiquidHighlight;
            UpdateSliderLabels();
        }
        finally
        {
            _syncingSliders = false;
        }
    }

    private void UpdateSliderLabels()
    {
        RefractionValText.Text = $"{Math.Round(_baseAppearance.LiquidRefraction * 100)}%";
        EdgeValText.Text = $"{Math.Round(_baseAppearance.LiquidEdgeThickness * 100)}%";
        ClarityValText.Text = $"{_baseAppearance.LiquidClarity:F1} px";
        TintValText.Text = $"{Math.Round(_baseAppearance.LiquidTint * 100)}%";
        HighlightValText.Text = $"{Math.Round(_baseAppearance.LiquidHighlight * 100)}%";
    }

    private void OnTuningSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSliders || !IsLoaded) return;

        _baseAppearance.LiquidRefraction = Math.Round(RefractionSlider.Value, 2);
        _baseAppearance.LiquidEdgeThickness = Math.Round(EdgeSlider.Value, 2);
        _baseAppearance.LiquidClarity = Math.Round(ClaritySlider.Value, 1);
        _baseAppearance.LiquidTint = Math.Round(TintSlider.Value, 2);
        _baseAppearance.LiquidHighlight = Math.Round(HighlightSlider.Value, 2);
        UpdateSliderLabels();

        foreach (var panel in new[] { PopupGlassPanel, ControlsGlassPanel, TooltipGlassPanel, DockGlassPanel })
        {
            panel.UpdateLiquidParams(_baseAppearance, _isDarkMode, _wallpaperSampleColor);
        }
    }

    private void OnResetTuningClick(object sender, RoutedEventArgs e)
    {
        var def = new AppearanceConfig();
        _baseAppearance.LiquidRefraction = def.LiquidRefraction;
        _baseAppearance.LiquidEdgeThickness = def.LiquidEdgeThickness;
        _baseAppearance.LiquidClarity = def.LiquidClarity;
        _baseAppearance.LiquidTint = def.LiquidTint;
        _baseAppearance.LiquidHighlight = def.LiquidHighlight;
        SyncSlidersFromAppearance();
        foreach (var panel in new[] { PopupGlassPanel, ControlsGlassPanel, TooltipGlassPanel, DockGlassPanel })
        {
            panel.UpdateLiquidParams(_baseAppearance, _isDarkMode, _wallpaperSampleColor);
        }
    }

    /// <summary>
    /// Renders WallpaperCanvas to a bitmap and feeds the exact +40px padded sub-rectangle
    /// behind each gallery GlassPanel into LiquidGlassShaderEffect so every slider can be
    /// judged live on both dark and light wallpapers.
    /// </summary>
    private void RefreshWallpaperRefraction()
    {
        if (!LiquidGlassShaderEffect.IsSupported || WallpaperCanvas.ActualWidth <= 4 || WallpaperCanvas.ActualHeight <= 4)
            return;

        int w = Math.Max(1, (int)Math.Round(WallpaperCanvas.ActualWidth));
        int h = Math.Max(1, (int)Math.Round(WallpaperCanvas.ActualHeight));

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(WallpaperCanvas);
        rtb.Freeze();
        _wallpaperSnapshot = rtb;

        var fullSize = new Size(w, h);
        foreach (var panel in new[] { PopupGlassPanel, ControlsGlassPanel, TooltipGlassPanel, DockGlassPanel })
        {
            if (panel.ActualWidth <= 4 || panel.ActualHeight <= 4) continue;
            Point rel = panel.TranslatePoint(new Point(0, 0), WallpaperCanvas);
            var uvOff = new Point(Math.Clamp(rel.X / w, 0, 1), Math.Clamp(rel.Y / h, 0, 1));
            var uvScale = new Size(Math.Clamp(panel.ActualWidth / w, 0.01, 1), Math.Clamp(panel.ActualHeight / h, 0.01, 1));
            var frame = new LiquidBackdropFrame(_wallpaperSnapshot, _wallpaperSampleColor, uvOff, uvScale, fullSize);
            if (panel.EnableLiquidGlass(_baseAppearance, _isDarkMode))
            {
                panel.UpdateLiquidBackdrop(frame, _baseAppearance, _isDarkMode);
            }
        }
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
