using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Views.Controls;

/// <summary>
/// Reusable Apple Liquid Glass surface container used across the dock, widget popups,
/// tooltips, Quick Launcher, Settings window, and StyleGallery.
/// - When Liquid Glass is active: hides frosted layers (tint gradient, noise, saturation lift,
///   top sheen) and renders only the live refracted ps_3_0 backdrop, thin specular edge,
///   cursor-reactive highlight arc (max 6px shift, 0% idle CPU), and dual shadows.
/// - On automatic fallback (shader/capture failure, Battery Saver, Windows transparency off):
///   reveals a clean clear tinted fallback glass fill.
/// </summary>
[TemplatePart(Name = PartShadowClipHost, Type = typeof(Grid))]
[TemplatePart(Name = PartSurfaceHost, Type = typeof(Grid))]
[TemplatePart(Name = PartContentClipHost, Type = typeof(Grid))]
[TemplatePart(Name = PartFrostedLayers, Type = typeof(Grid))]
[TemplatePart(Name = PartLiquidClipHost, Type = typeof(Grid))]
[TemplatePart(Name = PartLiquidBackdropImage, Type = typeof(Image))]
[TemplatePart(Name = PartTintLayer, Type = typeof(Border))]
[TemplatePart(Name = PartSpecularClipHost, Type = typeof(Grid))]
[TemplatePart(Name = PartSpecularArc, Type = typeof(Border))]
public sealed class GlassPanel : ContentControl
{
    private const string PartShadowClipHost = "PART_ShadowClipHost";
    private const string PartSurfaceHost = "PART_SurfaceHost";
    private const string PartContentClipHost = "PART_ContentClipHost";
    private const string PartFrostedLayers = "PART_FrostedLayers";
    private const string PartLiquidClipHost = "PART_LiquidClipHost";
    private const string PartLiquidShaderHost = "PART_LiquidShaderHost";
    private const string PartLiquidBackdropImage = "PART_LiquidBackdropImage";
    private const string PartTintLayer = "PART_TintLayer";
    private const string PartSpecularClipHost = "PART_SpecularClipHost";
    private const string PartSpecularArc = "PART_SpecularArc";

    private static readonly ImageBrush FrozenNoiseBrush = CreateFrozenNoiseBrush();

    private Grid? _shadowClipHost;
    private Grid? _surfaceHost;
    private Grid? _contentClipHost;
    private Grid? _frostedLayers;
    private Grid? _liquidClipHost;
    private Grid? _liquidShaderHost;
    private Image? _liquidBackdropImage;
    private BlurEffect? _gpuFrostEffect;
    private Border? _tintLayer;
    private Grid? _specularClipHost;
    private Border? _specularArc;
    private TranslateTransform? _specularTranslate;

    // Liquid Glass shader state
    private LiquidGlassShaderEffect? _liquidEffect;
    private Color _lastShaderTint;
    private bool _liquidGlassActive;

    // Specular highlight spring state (idle-stopped -> 0% CPU when mouse is not moving)
    private bool _specularActive;
    private double _targetSpecX;
    private double _targetSpecY;
    private double _currentSpecX;
    private double _currentSpecY;
    private double _velSpecX;
    private double _velSpecY;
    private double _targetSpecOpacity;
    private double _currentSpecOpacity;
    private bool _specularHooked;
    private long _lastSpecTick;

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

    public static readonly DependencyProperty OuterCornerRadiusProperty =
        DependencyProperty.Register(
            nameof(OuterCornerRadius),
            typeof(CornerRadius),
            typeof(GlassPanel),
            new PropertyMetadata(new CornerRadius(21)));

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

    public static readonly DependencyProperty AutoCaptureOnLoadedProperty =
        DependencyProperty.Register(
            nameof(AutoCaptureOnLoaded),
            typeof(bool),
            typeof(GlassPanel),
            new PropertyMetadata(false));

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

    public CornerRadius OuterCornerRadius
    {
        get => (CornerRadius)GetValue(OuterCornerRadiusProperty);
        private set => SetValue(OuterCornerRadiusProperty, value);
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

    public bool AutoCaptureOnLoaded
    {
        get => (bool)GetValue(AutoCaptureOnLoadedProperty);
        set => SetValue(AutoCaptureOnLoadedProperty, value);
    }

    public bool IsLiquidGlassActive => _liquidGlassActive;

    public GlassPanel()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        UpdateDerivedCornerRadii();
        SizeChanged += (_, _) =>
        {
            UpdateClips();
            SyncLiquidShaderGeometry();
        };
        Loaded += OnPanelLoaded;
        Unloaded += (_, _) =>
        {
            DetachSpecularLoop();
            if (AutoCaptureOnLoaded) DisableLiquidGlass();
        };
    }

    private void OnPanelLoaded(object sender, RoutedEventArgs e)
    {
        if (!AutoCaptureOnLoaded) return;
        var appCfg = (Application.Current as App)?.SettingsService?.Current.Appearance ?? new AppearanceConfig();
        if (GlassWindowHelper.GetAutomaticFallbackReason(appCfg) is not null) return;

        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (!IsVisible || ActualWidth < 6 || ActualHeight < 6) return;
                var dpi = VisualTreeHelper.GetDpi(this);
                double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

                Point pt = PointToScreen(new Point(0, 0));
                int w = (int)Math.Round(ActualWidth * dpiX);
                int h = (int)Math.Round(ActualHeight * dpiY);
                var rect = new NativeMethods.RECT
                {
                    Left = (int)Math.Round(pt.X),
                    Top = (int)Math.Round(pt.Y),
                    Right = (int)Math.Round(pt.X) + w,
                    Bottom = (int)Math.Round(pt.Y) + h
                };

                var ownerWin = Window.GetWindow(this);
                var snap = DesktopBackdropCaptureService.CaptureSingleSnapshot(ownerWin, rect, dpiX, dpiY);
                if (snap.HasValue)
                {
                    var appCfg = (Application.Current as App)?.SettingsService?.Current.Appearance ?? new AppearanceConfig();
                    bool isDark = ThemeService.BuildPalette(appCfg).IsDarkMode;
                    if (EnableLiquidGlass(appCfg, isDark))
                    {
                        UpdateLiquidBackdrop(snap.Value, appCfg, isDark);
                    }
                }
            }
            catch
            {
                // Transient tooltip capture is strictly best-effort.
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _shadowClipHost = GetTemplateChild(PartShadowClipHost) as Grid;
        _surfaceHost = GetTemplateChild(PartSurfaceHost) as Grid;
        _contentClipHost = GetTemplateChild(PartContentClipHost) as Grid;
        _frostedLayers = GetTemplateChild(PartFrostedLayers) as Grid;
        _liquidClipHost = GetTemplateChild(PartLiquidClipHost) as Grid;
        _liquidShaderHost = GetTemplateChild(PartLiquidShaderHost) as Grid;
        _liquidBackdropImage = GetTemplateChild(PartLiquidBackdropImage) as Image;
        _tintLayer = GetTemplateChild(PartTintLayer) as Border;
        _specularClipHost = GetTemplateChild(PartSpecularClipHost) as Grid;
        _specularArc = GetTemplateChild(PartSpecularArc) as Border;

        if (_specularArc is not null)
        {
            _specularTranslate = new TranslateTransform(0, 0);
            _specularArc.RenderTransform = _specularTranslate;
        }

        UpdateDerivedCornerRadii();
        UpdateClips();

        if (_liquidGlassActive)
        {
            ApplyLiquidEffectVisualState();
        }
    }

    #region Liquid Glass Shader API

    public bool EnableLiquidGlass(AppearanceConfig appearance, bool isDarkMode) =>
        EnableLiquidGlass(
            appearance,
            appearance.LiquidClarity,
            appearance.LiquidRefraction,
            appearance.LiquidEdgeThickness,
            appearance.GlassTransparency,
            appearance.LiquidHighlight,
            isDarkMode);

    public bool EnableLiquidGlass(
        AppearanceConfig appearance,
        double clarityPx,
        double refractionStrength,
        double edgeThickness,
        double transparencyAmount,
        double highlightStrength,
        bool isDarkMode)
    {
        if (!LiquidGlassShaderEffect.IsSupported) return false;

        try
        {
            _liquidEffect ??= new LiquidGlassShaderEffect();
            _liquidEffect.Clarity = Math.Clamp(clarityPx, 0.0, 3.0);
            _liquidEffect.RefractionStrength = Math.Clamp(refractionStrength, 0.0, 2.0);
            _liquidEffect.EdgeThickness = Math.Clamp(edgeThickness, 0.15, 0.75);
            _liquidEffect.HighlightStrength = Math.Clamp(highlightStrength, 0.0, 2.0);

            ApplyGpuFrost(appearance.GlassFrost);

            Color initialTint = ComputeNeutralGlassTint(appearance, null, isDarkMode);
            _lastShaderTint = initialTint;
            _liquidEffect.BeginAnimation(LiquidGlassShaderEffect.TintColorProperty, null);
            _liquidEffect.TintColor = initialTint;

            _liquidGlassActive = true;
            ApplyLiquidEffectVisualState();
            SyncLiquidShaderGeometry();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not initialize LiquidGlassShaderEffect: {ex.Message}");
            DisableLiquidGlass();
            return false;
        }
    }

    public void UpdateLiquidParams(AppearanceConfig appearance, bool isDarkMode, Color? avgBackdrop = null)
    {
        if (!_liquidGlassActive || _liquidEffect is null) return;

        _liquidEffect.Clarity = Math.Clamp(appearance.LiquidClarity, 0.0, 3.0);
        _liquidEffect.RefractionStrength = Math.Clamp(appearance.LiquidRefraction, 0.0, 2.0);
        _liquidEffect.EdgeThickness = Math.Clamp(appearance.LiquidEdgeThickness, 0.15, 0.75);
        _liquidEffect.HighlightStrength = Math.Clamp(appearance.LiquidHighlight, 0.0, 2.0);
        ApplyGpuFrost(appearance.GlassFrost);

        Color tint = ComputeNeutralGlassTint(appearance, avgBackdrop, isDarkMode);
        _lastShaderTint = tint;
        _liquidEffect.BeginAnimation(LiquidGlassShaderEffect.TintColorProperty, null);
        _liquidEffect.TintColor = tint;
        SyncLiquidShaderGeometry();
    }

    public void UpdateLiquidBackdrop(LiquidBackdropFrame frame, AppearanceConfig appearance, bool isDarkMode)
    {
        if (!_liquidGlassActive || _liquidEffect is null || _liquidBackdropImage is null) return;

        if (!ReferenceEquals(_liquidBackdropImage.Source, frame.Bitmap))
        {
            _liquidBackdropImage.Source = frame.Bitmap;
        }

        _liquidEffect.Clarity = Math.Clamp(appearance.LiquidClarity, 0.0, 3.0);
        _liquidEffect.RefractionStrength = Math.Clamp(appearance.LiquidRefraction, 0.0, 2.0);
        _liquidEffect.EdgeThickness = Math.Clamp(appearance.LiquidEdgeThickness, 0.15, 0.75);
        _liquidEffect.HighlightStrength = Math.Clamp(appearance.LiquidHighlight, 0.0, 2.0);
        _liquidEffect.PillUvOffset = frame.PillUvOffset;
        _liquidEffect.PillUvScale = frame.PillUvScale;
        _liquidEffect.TextureSize = frame.TextureDipSize;
        ApplyGpuFrost(appearance.GlassFrost);

        Color nextTint = ComputeNeutralGlassTint(appearance, frame.AverageColor, isDarkMode);

        if (ColorDiff(nextTint, _lastShaderTint) >= 5)
        {
            _lastShaderTint = nextTint;
            if (GlassWindowHelper.AreAnimationsEnabled())
            {
                var anim = new ColorAnimation(nextTint, TimeSpan.FromMilliseconds(300))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                _liquidEffect.BeginAnimation(LiquidGlassShaderEffect.TintColorProperty, anim);
            }
            else
            {
                _liquidEffect.BeginAnimation(LiquidGlassShaderEffect.TintColorProperty, null);
                _liquidEffect.TintColor = nextTint;
            }
        }
    }

    public void DisableLiquidGlass()
    {
        _liquidGlassActive = false;

        if (_liquidShaderHost is not null)
        {
            _liquidShaderHost.Effect = null;
        }

        if (_liquidBackdropImage is not null)
        {
            _liquidBackdropImage.Effect = null;
            _liquidBackdropImage.Source = null;
        }

        if (_liquidClipHost is not null)
        {
            _liquidClipHost.Visibility = Visibility.Collapsed;
        }

        if (_frostedLayers is not null)
        {
            _frostedLayers.Visibility = Visibility.Visible;
        }
    }

    private void ApplyGpuFrost(double frostPx)
    {
        if (_liquidBackdropImage is null) return;
        double radius = Math.Clamp(frostPx, 0.0, 16.0);
        if (radius <= 0.15)
        {
            if (_liquidBackdropImage.Effect is not null) _liquidBackdropImage.Effect = null;
            return;
        }

        _gpuFrostEffect ??= new BlurEffect
        {
            KernelType = KernelType.Gaussian,
            RenderingBias = RenderingBias.Performance
        };
        if (Math.Abs(_gpuFrostEffect.Radius - radius) > 0.05)
        {
            _gpuFrostEffect.Radius = radius;
        }
        if (!ReferenceEquals(_liquidBackdropImage.Effect, _gpuFrostEffect))
        {
            _liquidBackdropImage.Effect = _gpuFrostEffect;
        }
    }

    private void ApplyLiquidEffectVisualState()
    {
        if (_liquidShaderHost is not null)
        {
            _liquidShaderHost.Effect = _liquidEffect;
        }
        else if (_liquidBackdropImage is not null)
        {
            _liquidBackdropImage.Effect = _liquidEffect;
        }

        if (_liquidClipHost is not null)
        {
            _liquidClipHost.Visibility = Visibility.Visible;
        }

        if (_frostedLayers is not null)
        {
            _frostedLayers.Visibility = Visibility.Collapsed;
        }
    }

    private void SyncLiquidShaderGeometry()
    {
        if (!_liquidGlassActive || _liquidEffect is null) return;
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        _liquidEffect.Resolution = new Size(ActualWidth, ActualHeight);
        _liquidEffect.CornerRadius = CornerRadius.TopLeft;
    }

    /// <summary>
    /// Computes pure neutral glassmorphism tint (R=G=B by default) + adaptive neutral legibility scrim:
    /// - If backdrop luminance L > 0.60: adds black 10%
    /// - If L < 0.35: adds white 10%
    /// - Linearly interpolates in between (smoothed over 300ms on GPU).
    /// </summary>
    internal static Color ComputeNeutralGlassTint(AppearanceConfig appearance, Color? avgBehind, bool isDarkMode)
    {
        Color accent = appearance.MatchWindowsAccent
            ? GlassWindowHelper.GetWindowsAccentColor()
            : GlassWindowHelper.GetWindowsAccentColor(appearance.CustomAccentHex);

        Color baseRgb = ThemeService.ResolveGlassTintRgb(appearance, accent);
        double baseAlpha = Math.Clamp(appearance.GlassTransparency, 0.0, 0.60);

        if (!avgBehind.HasValue)
        {
            byte a = (byte)Math.Clamp(Math.Round(baseAlpha * 255.0), 0, 180);
            return Color.FromArgb(a, baseRgb.R, baseRgb.G, baseRgb.B);
        }

        // Measure pure perceptual luminance L of the captured backdrop
        double luma = (0.2126 * avgBehind.Value.R + 0.7152 * avgBehind.Value.G + 0.0722 * avgBehind.Value.B) / 255.0;

        // Neutral adaptive legibility scrim:
        // L < 0.35 => +10% white; L > 0.60 => +10% black; smoothly interpolated across [0.35, 0.60]
        double scrimAlpha = 0.0;
        double scrimRgb = 255.0;
        if (luma > 0.60)
        {
            scrimAlpha = 0.10;
            scrimRgb = 0.0;
        }
        else if (luma < 0.35)
        {
            scrimAlpha = 0.10;
            scrimRgb = 255.0;
        }
        else
        {
            // Midpoint 0.475 -> 0 scrim; smoothly rises to 0.10 toward either end
            double mid = 0.475;
            if (luma < mid)
            {
                scrimAlpha = ((mid - luma) / (mid - 0.35)) * 0.10;
                scrimRgb = 255.0;
            }
            else
            {
                scrimAlpha = ((luma - mid) / (0.60 - mid)) * 0.10;
                scrimRgb = 0.0;
            }
        }

        // Porter-Duff source-over composite of scrim over base tint (keeps pure R=G=B when Neutral!)
        double outAlpha = scrimAlpha + baseAlpha * (1.0 - scrimAlpha);
        if (outAlpha <= 0.001) return Color.FromArgb(0, baseRgb.R, baseRgb.G, baseRgb.B);

        double r = (scrimRgb * scrimAlpha + baseRgb.R * baseAlpha * (1.0 - scrimAlpha)) / outAlpha;
        double g = (scrimRgb * scrimAlpha + baseRgb.G * baseAlpha * (1.0 - scrimAlpha)) / outAlpha;
        double b = (scrimRgb * scrimAlpha + baseRgb.B * baseAlpha * (1.0 - scrimAlpha)) / outAlpha;

        return Color.FromArgb(
            (byte)Math.Clamp(Math.Round(outAlpha * 255.0), 0, 200),
            (byte)Math.Clamp(Math.Round(r), 0, 255),
            (byte)Math.Clamp(Math.Round(g), 0, 255),
            (byte)Math.Clamp(Math.Round(b), 0, 255));
    }

    private static int ColorDiff(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) + Math.Abs(a.A - b.A);

    #endregion

    #region Cursor-Reactive Specular Highlight Arc (Spring, Max 6px Shift, 0% Idle CPU)

    public void UpdateSpecularPointer(Point localPosition)
    {
        if (_specularArc is null || _specularTranslate is null || ActualWidth <= 10 || ActualHeight <= 10) return;
        if (GlassWindowHelper.IsHighContrastActive) return;

        double normX = Math.Clamp(localPosition.X / ActualWidth, 0.0, 1.0);
        double normY = Math.Clamp(localPosition.Y / ActualHeight, 0.0, 1.0);

        double arcWidth = Math.Min(ActualWidth, Math.Clamp(ActualWidth * 0.42, 80.0, 240.0));
        if (Math.Abs(_specularArc.Width - arcWidth) > 1.0)
        {
            _specularArc.Width = arcWidth;
        }

        double maxTravelX = Math.Max(0.0, ActualWidth - arcWidth);
        double desiredX = (normX * maxTravelX) + ((normX - 0.5) * 12.0);
        _targetSpecX = Math.Clamp(desiredX, 0.0, maxTravelX);
        _targetSpecY = Math.Clamp((normY - 0.5) * 12.0, -6.0, 6.0);
        _targetSpecOpacity = 0.85;

        if (!_specularActive)
        {
            _specularActive = true;
            _currentSpecX = _targetSpecX;
            _currentSpecY = _targetSpecY;
        }

        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            _currentSpecX = _targetSpecX;
            _currentSpecY = _targetSpecY;
            _currentSpecOpacity = _targetSpecOpacity;
            _specularTranslate.X = _currentSpecX;
            _specularTranslate.Y = _currentSpecY;
            _specularArc.Opacity = _currentSpecOpacity;
            return;
        }

        EnsureSpecularLoop();
    }

    public void ClearSpecularPointer()
    {
        if (!_specularActive && _currentSpecOpacity <= 0.001) return;

        _specularActive = false;
        _targetSpecOpacity = 0.0;
        _targetSpecY = 0.0;

        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            _currentSpecOpacity = 0.0;
            if (_specularArc is not null) _specularArc.Opacity = 0.0;
            DetachSpecularLoop();
            return;
        }

        EnsureSpecularLoop();
    }

    private void EnsureSpecularLoop()
    {
        if (_specularHooked) return;
        _specularHooked = true;
        _lastSpecTick = Environment.TickCount64;
        CompositionTarget.Rendering += OnSpecularRendering;
    }

    private void DetachSpecularLoop()
    {
        if (!_specularHooked) return;
        _specularHooked = false;
        CompositionTarget.Rendering -= OnSpecularRendering;
    }

    private void OnSpecularRendering(object? sender, EventArgs e)
    {
        if (_specularArc is null || _specularTranslate is null)
        {
            DetachSpecularLoop();
            return;
        }

        long now = Environment.TickCount64;
        double dt = Math.Clamp((now - _lastSpecTick) / 1000.0, 0.004, 0.05);
        _lastSpecTick = now;

        const double omega = 22.0;
        StepSpring(ref _currentSpecX, ref _velSpecX, _targetSpecX, omega, dt);
        StepSpring(ref _currentSpecY, ref _velSpecY, _targetSpecY, omega, dt);
        _currentSpecOpacity += (_targetSpecOpacity - _currentSpecOpacity) * Math.Min(1.0, dt * 12.0);

        _specularTranslate.X = _currentSpecX;
        _specularTranslate.Y = _currentSpecY;
        _specularArc.Opacity = Math.Clamp(_currentSpecOpacity, 0.0, 1.0);

        bool settled = Math.Abs(_targetSpecX - _currentSpecX) < 0.15
            && Math.Abs(_targetSpecY - _currentSpecY) < 0.08
            && Math.Abs(_velSpecX) < 0.5
            && Math.Abs(_velSpecY) < 0.5
            && Math.Abs(_targetSpecOpacity - _currentSpecOpacity) < 0.01;

        if (settled)
        {
            _currentSpecX = _targetSpecX;
            _currentSpecY = _targetSpecY;
            _currentSpecOpacity = _targetSpecOpacity;
            _velSpecX = 0;
            _velSpecY = 0;
            _specularTranslate.X = _currentSpecX;
            _specularTranslate.Y = _currentSpecY;
            _specularArc.Opacity = _currentSpecOpacity;
            DetachSpecularLoop();
        }
    }

    private static void StepSpring(ref double value, ref double velocity, double target, double omega, double dt)
    {
        double f = 1.0 + (2.0 * dt * omega);
        double oo = omega * omega;
        double hoo = dt * oo;
        double hhoo = dt * hoo;
        double detInv = 1.0 / (f + hhoo);
        double detX = (f * value) + (dt * velocity) + (hhoo * target);
        double detV = velocity + (hoo * (target - value));
        value = detX * detInv;
        velocity = detV * detInv;
    }

    #endregion

    private static void OnGeometryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GlassPanel panel)
        {
            panel.UpdateDerivedCornerRadii();
            panel.UpdateClips();
            panel.SyncLiquidShaderGeometry();
        }
    }

    private void UpdateDerivedCornerRadii()
    {
        var r = CornerRadius;
        InnerCornerRadius = new CornerRadius(
            Math.Max(0, r.TopLeft - 1.0),
            Math.Max(0, r.TopRight - 1.0),
            Math.Max(0, r.BottomRight - 1.0),
            Math.Max(0, r.BottomLeft - 1.0));

        OuterCornerRadius = new CornerRadius(
            r.TopLeft > 0 ? r.TopLeft + 1.0 : 0,
            r.TopRight > 0 ? r.TopRight + 1.0 : 0,
            r.BottomRight > 0 ? r.BottomRight + 1.0 : 0,
            r.BottomLeft > 0 ? r.BottomLeft + 1.0 : 0);
    }

    private void UpdateClips()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        Geometry innerClip = BuildRoundedRectGeometry(w, h, CornerRadius);
        innerClip.Freeze();

        if (_contentClipHost is not null) _contentClipHost.Clip = innerClip;
        if (_frostedLayers is not null) _frostedLayers.Clip = innerClip;
        if (_liquidClipHost is not null) _liquidClipHost.Clip = innerClip;
        if (_specularClipHost is not null) _specularClipHost.Clip = innerClip;

        if (_shadowClipHost is not null && ShowShadow)
        {
            const double bleed = 64.0;
            double rad = CornerRadius.TopLeft;
            var outer = new RectangleGeometry(new Rect(-bleed, -bleed, w + (bleed * 2), h + (bleed * 2)));
            var inner = new RectangleGeometry(new Rect(-0.5, -0.5, w + 1.0, h + 1.0), rad + 0.5, rad + 0.5);
            var excluded = new CombinedGeometry(GeometryCombineMode.Exclude, outer, inner);
            excluded.Freeze();
            _shadowClipHost.Clip = excluded;
        }
    }

    private static Geometry BuildRoundedRectGeometry(double w, double h, CornerRadius cr)
    {
        if (Math.Abs(cr.TopLeft - cr.TopRight) < 0.01
            && Math.Abs(cr.TopLeft - cr.BottomRight) < 0.01
            && Math.Abs(cr.TopLeft - cr.BottomLeft) < 0.01)
        {
            return new RectangleGeometry(new Rect(0, 0, w, h), cr.TopLeft, cr.TopLeft);
        }

        double maxR = Math.Min(w, h) * 0.5;
        double tl = Math.Clamp(cr.TopLeft, 0, maxR);
        double tr = Math.Clamp(cr.TopRight, 0, maxR);
        double br = Math.Clamp(cr.BottomRight, 0, maxR);
        double bl = Math.Clamp(cr.BottomLeft, 0, maxR);

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(tl, 0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(w - tr, 0), true, false);
            if (tr > 0) ctx.ArcTo(new Point(w, tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(w, h - br), true, false);
            if (br > 0) ctx.ArcTo(new Point(w - br, h), new Size(br, br), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(bl, h), true, false);
            if (bl > 0) ctx.ArcTo(new Point(0, h - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(0, tl), true, false);
            if (tl > 0) ctx.ArcTo(new Point(tl, 0), new Size(tl, tl), 0, false, SweepDirection.Clockwise, true, false);
        }
        return geo;
    }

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
