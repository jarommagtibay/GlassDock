using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace GlassDock.Views.Controls;

/// <summary>
/// Reusable "Liquid Glass" surface container used across the dock, widget popups,
/// tooltips, Quick Launcher, Settings window, and StyleGallery.
/// Stacks all 8 frosted glass layers cleanly with frozen noise texture and interior-clipped
/// dual GPU-cached shadows (32px ambient + 6px contact) so shadows never darken translucent glass.
/// </summary>
[TemplatePart(Name = PartShadowClipHost, Type = typeof(Grid))]
[TemplatePart(Name = PartSurfaceHost, Type = typeof(Grid))]
[TemplatePart(Name = PartContentClipHost, Type = typeof(Grid))]
public sealed class GlassPanel : ContentControl
{
    private const string PartShadowClipHost = "PART_ShadowClipHost";
    private const string PartSurfaceHost = "PART_SurfaceHost";
    private const string PartContentClipHost = "PART_ContentClipHost";

    private static readonly ImageBrush FrozenNoiseBrush = CreateFrozenNoiseBrush();

    private Grid? _shadowClipHost;
    private Grid? _surfaceHost;
    private Grid? _contentClipHost;

    static GlassPanel()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(GlassPanel),
            new FrameworkPropertyMetadata(typeof(GlassPanel)));
    }

    public static ImageBrush NoiseTileBrush => FrozenNoiseBrush;

    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(
            nameof(CornerRadius),
            typeof(CornerRadius),
            typeof(GlassPanel),
            new FrameworkPropertyMetadata(new CornerRadius(20), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryChanged));

    public static readonly DependencyProperty InnerCornerRadiusProperty =
        DependencyProperty.Register(
            nameof(InnerCornerRadius),
            typeof(CornerRadius),
            typeof(GlassPanel),
            new PropertyMetadata(new CornerRadius(19)));

    public static readonly DependencyProperty ShowShadowProperty =
        DependencyProperty.Register(
            nameof(ShowShadow),
            typeof(bool),
            typeof(GlassPanel),
            new PropertyMetadata(true));

    public static readonly DependencyProperty TintOverrideBrushProperty =
        DependencyProperty.Register(
            nameof(TintOverrideBrush),
            typeof(Brush),
            typeof(GlassPanel),
            new PropertyMetadata(null));

    public static readonly DependencyProperty BackdropImageSourceProperty =
        DependencyProperty.Register(
            nameof(BackdropImageSource),
            typeof(ImageSource),
            typeof(GlassPanel),
            new PropertyMetadata(null));

    public static readonly DependencyProperty BackdropImageOpacityProperty =
        DependencyProperty.Register(
            nameof(BackdropImageOpacity),
            typeof(double),
            typeof(GlassPanel),
            new PropertyMetadata(0.35));

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public CornerRadius InnerCornerRadius
    {
        get => (CornerRadius)GetValue(InnerCornerRadiusProperty);
        private set => SetValue(InnerCornerRadiusProperty, value);
    }

    public bool ShowShadow
    {
        get => (bool)GetValue(ShowShadowProperty);
        set => SetValue(ShowShadowProperty, value);
    }

    public Brush? TintOverrideBrush
    {
        get => (Brush?)GetValue(TintOverrideBrushProperty);
        set => SetValue(TintOverrideBrushProperty, value);
    }

    public ImageSource? BackdropImageSource
    {
        get => (ImageSource?)GetValue(BackdropImageSourceProperty);
        set => SetValue(BackdropImageSourceProperty, value);
    }

    public double BackdropImageOpacity
    {
        get => (double)GetValue(BackdropImageOpacityProperty);
        set => SetValue(BackdropImageOpacityProperty, value);
    }

    public GlassPanel()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        UpdateInnerCornerRadius();
        SizeChanged += (_, _) => UpdateClips();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _shadowClipHost = GetTemplateChild(PartShadowClipHost) as Grid;
        _surfaceHost = GetTemplateChild(PartSurfaceHost) as Grid;
        _contentClipHost = GetTemplateChild(PartContentClipHost) as Grid;
        UpdateInnerCornerRadius();
        UpdateClips();
    }

    private static void OnGeometryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GlassPanel panel)
        {
            panel.UpdateInnerCornerRadius();
            panel.UpdateClips();
        }
    }

    private void UpdateInnerCornerRadius()
    {
        var r = CornerRadius;
        InnerCornerRadius = new CornerRadius(
            Math.Max(0, r.TopLeft - 1.0),
            Math.Max(0, r.TopRight - 1.0),
            Math.Max(0, r.BottomRight - 1.0),
            Math.Max(0, r.BottomLeft - 1.0));
    }

    private void UpdateClips()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double rad = CornerRadius.TopLeft;

        // Clip interior layers (noise, sheen, optional blurred album art) strictly to the rounded shape
        if (_contentClipHost is not null)
        {
            var innerClip = new RectangleGeometry(new Rect(0, 0, w, h), rad, rad);
            innerClip.Freeze();
            _contentClipHost.Clip = innerClip;
        }

        // Clip out the interior of the shadow layer so translucent glass remains crystal clear
        if (_shadowClipHost is not null && ShowShadow)
        {
            const double bleed = 64.0;
            var outer = new RectangleGeometry(new Rect(-bleed, -bleed, w + (bleed * 2), h + (bleed * 2)));
            var inner = new RectangleGeometry(new Rect(-0.5, -0.5, w + 1.0, h + 1.0), rad + 0.5, rad + 0.5);
            var excluded = new CombinedGeometry(GeometryCombineMode.Exclude, outer, inner);
            excluded.Freeze();
            _shadowClipHost.Clip = excluded;
        }
    }

    /// <summary>
    /// Generates a deterministic, seamless 64x64 grayscale frosted-glass grain bitmap once
    /// and freezes both BitmapSource and tiled ImageBrush for zero runtime overhead.
    /// </summary>
    private static ImageBrush CreateFrozenNoiseBrush()
    {
        const int size = 64;
        byte[] pixels = new byte[size * size * 4];
        uint seed = 0x9E3779B9;

        for (int i = 0; i < pixels.Length; i += 4)
        {
            seed ^= seed << 13;
            seed ^= seed >> 17;
            seed ^= seed << 5;
            byte v = (byte)(seed & 0xFF);
            pixels[i] = v;
            pixels[i + 1] = v;
            pixels[i + 2] = v;
            pixels[i + 3] = 255;
        }

        var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        bmp.Freeze();

        var brush = new ImageBrush(bmp)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, size, size),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None
        };
        brush.Freeze();
        return brush;
    }
}
