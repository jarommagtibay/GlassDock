using System.Windows;
using System.Windows.Media;
using GlassDock.Core;

namespace GlassDock.Views;

/// <summary>
/// Click-through backdrop window synchronized strictly behind DockWindow's glass pill.
/// Isolating Acrylic blur to this rounded-region HWND keeps the 22px rounded corners crisp
/// while leaving DockWindow unclipped for soft drop shadows, hover magnification, and bounce animations.
/// </summary>
public partial class DockBackdropWindow : Window
{
    private Color _pendingTintColor;
    private bool _acrylicRequested;
    private int _lastWidthPx = -1;
    private int _lastHeightPx = -1;
    private int _lastCornerRadiusPx = -1;

    public bool IsAcrylicActive { get; private set; }

    public DockBackdropWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowBackdropHelper.ApplyDockWindowStyles(this, clickThrough: true);

        if (_acrylicRequested)
        {
            IsAcrylicActive = WindowBackdropHelper.TryEnableAcrylicBlur(this, _pendingTintColor);
        }
    }

    public bool SetAcrylicEnabled(bool enabled, Color tintColor)
    {
        _acrylicRequested = enabled;
        _pendingTintColor = tintColor;

        if (!enabled)
        {
            IsAcrylicActive = false;
            if (IsLoaded)
            {
                WindowBackdropHelper.DisableBlur(this);
            }

            if (IsVisible)
            {
                Hide();
            }

            return false;
        }

        if (!IsVisible)
        {
            Show();
        }

        IsAcrylicActive = WindowBackdropHelper.TryEnableAcrylicBlur(this, tintColor);
        if (!IsAcrylicActive && IsVisible)
        {
            Hide();
        }

        return IsAcrylicActive;
    }

    public void SyncToDockPill(Window dockWindow, int xPx, int yPx, int widthPx, int heightPx, int cornerRadiusPx)
    {
        if (!IsVisible || !IsAcrylicActive || widthPx <= 0 || heightPx <= 0)
        {
            return;
        }

        WindowBackdropHelper.PositionBackdropBehind(this, dockWindow, xPx, yPx, widthPx, heightPx);

        if (widthPx != _lastWidthPx || heightPx != _lastHeightPx || cornerRadiusPx != _lastCornerRadiusPx)
        {
            WindowBackdropHelper.ApplyRoundedWindowRegion(this, widthPx, heightPx, cornerRadiusPx);
            _lastWidthPx = widthPx;
            _lastHeightPx = heightPx;
            _lastCornerRadiusPx = cornerRadiusPx;
        }
    }
}
