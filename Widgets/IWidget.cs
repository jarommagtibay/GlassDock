using System.Windows;
using System.Windows.Media;

namespace GlassDock.Widgets;

/// <summary>
/// Shared contract for all modular GlassDock widgets.
/// Each widget is lazy-loaded only when enabled or first opened, and isolated via try/catch.
/// </summary>
public interface IWidget : IDisposable
{
    string Id { get; }
    string Title { get; }
    ImageSource? Icon { get; }
    string GlanceText { get; }
    UIElement CreatePopup();

    /// <summary>
    /// Optional custom dock tile visual (e.g. live clock face, media equalizer, pomodoro progress ring).
    /// Return null to use the standard Icon + GlanceText rendering.
    /// </summary>
    UIElement? CreateDockVisual() => null;

    /// <summary>
    /// Optional subtle tint gradient brush applied over the widget popup's GlassPanel
    /// (e.g. Weather condition gradient or Sticky Notes pastel tint).
    /// </summary>
    Brush? PopupTintBrush => null;

    /// <summary>
    /// Optional cached heavily-blurred backdrop image applied at 35% opacity behind the popup's GlassPanel
    /// (e.g. Media widget album-art color wash).
    /// </summary>
    ImageSource? PopupBackdropImage => null;

    /// <summary>
    /// Raised when GlanceText, Icon, or dock tile state updates.
    /// </summary>
    event EventHandler? Updated;

    /// <summary>
    /// Called when the widget's popup opens (resume popup-only polling here).
    /// </summary>
    void OnPopupOpened() { }

    /// <summary>
    /// Called when the widget's popup closes (pause popup-only polling here).
    /// </summary>
    void OnPopupClosed() { }

    /// <summary>
    /// Called when GlassDock enters or leaves fullscreen/lock/display-off suspend mode.
    /// Widgets should pause all background timers and animations while suspended.
    /// </summary>
    void SetSuspended(bool suspended) { }
}
