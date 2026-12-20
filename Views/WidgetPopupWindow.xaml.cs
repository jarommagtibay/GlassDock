using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Views;

/// <summary>
/// Shared 20px-radius liquid-glass popup shell (powered by GlassPanel) positioned 12px above
/// its anchor dock icon. Opens with 180ms scale(0.96->1)+fade, closes with 120ms fade+scale,
/// and respects Windows "Animation effects".
/// </summary>
public partial class WidgetPopupWindow : Window
{
    private const double OuterPaddingLeft = 36.0;
    private const double OuterPaddingBottom = 42.0;
    private const double GapAboveDockDip = 12.0;

    private readonly Action? _onClosedCallback;
    private readonly DesktopBackdropCaptureService _liquidCapture;
    private bool _isClosing;

    public string? OwnerWidgetId { get; }

    public WidgetPopupWindow(
        string? widgetId,
        string title,
        UIElement content,
        Action? onClosedCallback = null,
        Brush? tintOverride = null,
        ImageSource? backdropImage = null)
    {
        OwnerWidgetId = widgetId;
        _onClosedCallback = onClosedCallback;

        InitializeComponent();

        TitleText.Text = title;
        HeaderRow.Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Collapsed : Visibility.Visible;
        ContentHost.Content = content;

        PopupGlassPanel.TintOverrideBrush = tintOverride;
        PopupGlassPanel.BackdropImageSource = backdropImage;

        if (string.Equals(widgetId, "system-tray", StringComparison.OrdinalIgnoreCase))
        {
            PopupGlassPanel.CornerRadius = new CornerRadius(18);
            PopupGlassPanel.Padding = new Thickness(10);
        }

        _liquidCapture = new DesktopBackdropCaptureService(this, GetPopupPanelScreenRectPx, freezeOnOpenMode: true);
        _liquidCapture.FrameUpdated += OnPopupLiquidFrameUpdated;
        _liquidCapture.CaptureFailed += _ => PopupGlassPanel.DisableLiquidGlass();

        Deactivated += OnPopupDeactivated;
        PreviewKeyDown += OnPopupKeyDown;
        Closed += OnPopupClosed;
    }

    public void UpdateDecoration(Brush? tintOverride, ImageSource? backdropImage)
    {
        if (_isClosing) return;
        PopupGlassPanel.TintOverrideBrush = tintOverride;
        PopupGlassPanel.BackdropImageSource = backdropImage;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
                exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
                NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed applying toolwindow style to WidgetPopupWindow.", ex);
        }
    }

    public void ShowAnchoredTo(FrameworkElement anchorElement, DockPosition dockPosition)
    {
        Loaded += (_, _) =>
        {
            PositionRelativeToAnchor(anchorElement, dockPosition);
            StartPopupLiquidGlass();
            // Downloads/Tray load asynchronously and media sessions can appear or end while open.
            if (OwnerWidgetId is "stack-downloads" or "media" or "system-tray")
                SizeChanged += (_, _) =>
                {
                    if (!_isClosing && anchorElement.IsLoaded)
                    {
                        PositionRelativeToAnchor(anchorElement, dockPosition);
                        _liquidCapture.ForceRecaptureOnce();
                    }
                };
            PlayOpenAnimation();
        };

        Show();
        Activate();
    }

    private void PositionRelativeToAnchor(FrameworkElement anchorElement, DockPosition dockPosition)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            Point anchorTopLeftPx = anchorElement.PointToScreen(new Point(0, 0));
            double anchorLeftDip = anchorTopLeftPx.X / dpiX;
            double anchorTopDip = anchorTopLeftPx.Y / dpiY;
            double anchorW = anchorElement.ActualWidth;
            double anchorH = anchorElement.ActualHeight;

            var (_, monBoundsPx) = WindowBackdropHelper.GetPrimaryMonitorRects();
            double screenLeft = monBoundsPx.Left / dpiX;
            double screenTop = monBoundsPx.Top / dpiY;
            double screenRight = monBoundsPx.Right / dpiX;
            double screenBottom = monBoundsPx.Bottom / dpiY;

            double panelW = PopupGlassPanel.ActualWidth;
            double panelH = PopupGlassPanel.ActualHeight;
            double left;
            double top;

            switch (dockPosition)
            {
                case DockPosition.Left:
                    left = anchorLeftDip + anchorW + GapAboveDockDip - OuterPaddingLeft;
                    top = anchorTopDip + ((anchorH - ActualHeight) / 2.0);
                    break;
                case DockPosition.Right:
                    left = anchorLeftDip - panelW - GapAboveDockDip - OuterPaddingLeft;
                    top = anchorTopDip + ((anchorH - ActualHeight) / 2.0);
                    break;
                default:
                    left = anchorLeftDip + ((anchorW - ActualWidth) / 2.0);
                    // Sit GlassPanel cleanly 12px above the dock icon (compensating for transparent bottom shadow padding)
                    top = anchorTopDip - panelH - GapAboveDockDip - 24.0;
                    break;
            }

            Left = Math.Clamp(left, screenLeft - OuterPaddingLeft + 8.0, Math.Max(screenLeft, screenRight - ActualWidth + OuterPaddingLeft - 8.0));
            Top = Math.Clamp(top, screenTop - 12.0, Math.Max(screenTop, screenBottom - ActualHeight + OuterPaddingBottom - 8.0));
        }
        catch (Exception ex)
        {
            Logger.Error("Failed positioning WidgetPopupWindow.", ex);
        }
    }

    private void PlayOpenAnimation()
    {
        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            PopupGlassPanel.Opacity = 1.0;
            PopupScale.ScaleX = 1.0;
            PopupScale.ScaleY = 1.0;
            PopupSlide.Y = 0.0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        bool isTrayFlyout = string.Equals(OwnerWidgetId, "system-tray", StringComparison.OrdinalIgnoreCase);
        var dur = TimeSpan.FromMilliseconds(isTrayFlyout ? 150 : 180);
        double startScale = isTrayFlyout ? 0.97 : 0.96;

        PopupGlassPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        PopupScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(startScale, 1.0, dur) { EasingFunction = ease });
        PopupScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(startScale, 1.0, dur) { EasingFunction = ease });
        PopupSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(isTrayFlyout ? 6 : 8, 0, dur) { EasingFunction = ease });
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e) => SafeClose();

    private void OnPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SafeClose();
        }
    }

    private void OnPopupDeactivated(object? sender, EventArgs e) => SafeClose();

    public void SafeClose()
    {
        if (_isClosing) return;
        _isClosing = true;

        if (!GlassWindowHelper.AreAnimationsEnabled() || !IsVisible)
        {
            CloseImmediately();
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        bool isTrayFlyout = string.Equals(OwnerWidgetId, "system-tray", StringComparison.OrdinalIgnoreCase);
        var dur = TimeSpan.FromMilliseconds(isTrayFlyout ? 150 : 120);
        double endScale = isTrayFlyout ? 0.97 : 0.96;

        var fade = new DoubleAnimation(1, 0, dur) { EasingFunction = ease };
        fade.Completed += (_, _) => CloseImmediately();

        PopupGlassPanel.BeginAnimation(OpacityProperty, fade);
        PopupScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, endScale, dur) { EasingFunction = ease });
        PopupScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, endScale, dur) { EasingFunction = ease });
    }

    private void CloseImmediately()
    {
        try
        {
            if (IsLoaded) Close();
        }
        catch
        {
            // Already closed.
        }
    }

    private void StartPopupLiquidGlass()
    {
        if (_isClosing) return;
        var appCfg = (Application.Current as App)?.SettingsService?.Current.Appearance ?? new AppearanceConfig();
        if (GlassWindowHelper.GetAutomaticFallbackReason(appCfg) is not null) return;

        bool isDark = ThemeService.BuildPalette(appCfg).IsDarkMode;
        if (PopupGlassPanel.EnableLiquidGlass(appCfg, isDark))
        {
            if (!_liquidCapture.TryStart())
            {
                PopupGlassPanel.DisableLiquidGlass();
            }
        }
    }

    private NativeMethods.RECT? GetPopupPanelScreenRectPx()
    {
        if (_isClosing || !IsLoaded || !IsVisible || PopupGlassPanel.ActualWidth <= 0 || PopupGlassPanel.ActualHeight <= 0)
            return null;

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Point pt = PopupGlassPanel.PointToScreen(new Point(0, 0));
            int w = (int)Math.Round(PopupGlassPanel.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Round(PopupGlassPanel.ActualHeight * dpi.DpiScaleY);
            if (w <= 0 || h <= 0) return null;
            return new NativeMethods.RECT
            {
                Left = (int)Math.Round(pt.X),
                Top = (int)Math.Round(pt.Y),
                Right = (int)Math.Round(pt.X) + w,
                Bottom = (int)Math.Round(pt.Y) + h
            };
        }
        catch
        {
            return null;
        }
    }

    private void OnPopupLiquidFrameUpdated(LiquidBackdropFrame frame)
    {
        if (_isClosing || !IsVisible) return;
        var appCfg = (Application.Current as App)?.SettingsService?.Current.Appearance ?? new AppearanceConfig();
        bool isDark = ThemeService.BuildPalette(appCfg).IsDarkMode;
        PopupGlassPanel.UpdateLiquidBackdrop(frame, appCfg, isDark);
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _liquidCapture.Dispose();
        Deactivated -= OnPopupDeactivated;
        PreviewKeyDown -= OnPopupKeyDown;
        _onClosedCallback?.Invoke();
    }
}
