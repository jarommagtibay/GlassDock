using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Views;

/// <summary>
/// Shared rounded glass popup shell displayed directly above a dock widget icon.
/// Automatically dismisses on outside click (Deactivated) or Escape key.
/// </summary>
public partial class WidgetPopupWindow : Window
{
    private readonly Action? _onClosedCallback;
    private bool _isClosing;

    public string? OwnerWidgetId { get; }

    public WidgetPopupWindow(string? widgetId, string title, UIElement content, Action? onClosedCallback = null)
    {
        OwnerWidgetId = widgetId;
        _onClosedCallback = onClosedCallback;

        InitializeComponent();

        TitleText.Text = title;
        TitleText.Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Collapsed : Visibility.Visible;
        ContentHost.Content = content;

        PopupBorder.RenderTransformOrigin = new Point(0.5, 1.0);
        PopupBorder.RenderTransform = new TranslateTransform(0, 10);
        PopupBorder.Opacity = 0;

        Deactivated += OnPopupDeactivated;
        PreviewKeyDown += OnPopupKeyDown;
        Closed += OnPopupClosed;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Hide popup from Alt+Tab while still allowing text input (Sticky Notes, Settings, etc.)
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

            double left;
            double top;

            switch (dockPosition)
            {
                case DockPosition.Left:
                    left = anchorLeftDip + anchorW + 14.0;
                    top = anchorTopDip + (anchorH - ActualHeight) / 2.0;
                    break;
                case DockPosition.Right:
                    left = anchorLeftDip - ActualWidth - 14.0;
                    top = anchorTopDip + (anchorH - ActualHeight) / 2.0;
                    break;
                default:
                    left = anchorLeftDip + (anchorW - ActualWidth) / 2.0;
                    top = anchorTopDip - ActualHeight - 8.0;
                    break;
            }

            // Clamp safely inside monitor bounds
            Left = Math.Clamp(left, screenLeft + 8.0, Math.Max(screenLeft + 8.0, screenRight - ActualWidth - 8.0));
            Top = Math.Clamp(top, screenTop + 8.0, Math.Max(screenTop + 8.0, screenBottom - ActualHeight - 8.0));
        }
        catch (Exception ex)
        {
            Logger.Error("Failed positioning WidgetPopupWindow.", ex);
        }
    }

    private void PlayOpenAnimation()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var opacityAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease };
        var slideAnim = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };

        PopupBorder.BeginAnimation(OpacityProperty, opacityAnim);
        ((TranslateTransform)PopupBorder.RenderTransform).BeginAnimation(TranslateTransform.YProperty, slideAnim);
    }

    private void OnPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SafeClose();
        }
    }

    private void OnPopupDeactivated(object? sender, EventArgs e)
    {
        SafeClose();
    }

    public void SafeClose()
    {
        if (_isClosing) return;
        _isClosing = true;
        try
        {
            Close();
        }
        catch
        {
            // Already closing.
        }
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        Deactivated -= OnPopupDeactivated;
        PreviewKeyDown -= OnPopupKeyDown;
        _onClosedCallback?.Invoke();
    }
}
