using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using GlassDock.Core;
using GlassDock.Widgets;

namespace GlassDock.Services;

public sealed record WidgetDescriptor(string Id, string Title, string Description, Func<IWidget> Factory);

/// <summary>
/// Observable view-model wrapper for an active widget slot on the dock.
/// Isolates all widget property access behind try/catch so a widget fault never crashes the dock.
/// </summary>
public sealed class DockWidgetSlot : INotifyPropertyChanged, IDisposable
{
    private readonly IWidget _widget;
    private ImageSource? _icon;
    private string _glanceText = string.Empty;
    private UIElement? _dockVisual;
    private bool _isPopupOpen;
    private bool _isPressed;
    private bool _disposed;

    public string Id => _widget.Id;
    public string Title => _widget.Title;
    public IWidget Widget => _widget;

    public ImageSource? Icon
    {
        get => _icon;
        private set
        {
            if (!ReferenceEquals(_icon, value))
            {
                _icon = value;
                OnPropertyChanged();
            }
        }
    }

    public string GlanceText
    {
        get => _glanceText;
        private set
        {
            if (_glanceText != value)
            {
                _glanceText = value;
                OnPropertyChanged();
            }
        }
    }

    public UIElement? DockVisual
    {
        get => _dockVisual;
        private set
        {
            if (!ReferenceEquals(_dockVisual, value))
            {
                _dockVisual = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsPopupOpen
    {
        get => _isPopupOpen;
        set
        {
            if (_isPopupOpen != value)
            {
                _isPopupOpen = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSelected));
            }
        }
    }

    public bool IsPressed
    {
        get => _isPressed;
        set
        {
            if (_isPressed != value)
            {
                _isPressed = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSelected));
            }
        }
    }

    public bool IsSelected => _isPopupOpen || _isPressed;

    public DockWidgetSlot(IWidget widget)
    {
        _widget = widget;
        RefreshFromWidget();
        _widget.Updated += OnWidgetUpdated;
    }

    private void OnWidgetUpdated(object? sender, EventArgs e)
    {
        if (_disposed) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            RefreshFromWidget();
        }
        else
        {
            dispatcher.BeginInvoke(RefreshFromWidget);
        }
    }

    private void RefreshFromWidget()
    {
        try
        {
            Icon = _widget.Icon;
            GlanceText = _widget.GlanceText ?? string.Empty;
            DockVisual ??= _widget.CreateDockVisual();
        }
        catch (Exception ex)
        {
            Logger.Error($"Widget '{_widget.Id}' failed during dock refresh.", ex);
        }
    }

    public UIElement? SafeCreatePopup()
    {
        try
        {
            return _widget.CreatePopup();
        }
        catch (Exception ex)
        {
            Logger.Error($"Widget '{_widget.Id}' failed to create popup.", ex);
            return null;
        }
    }

    public void SafeNotifyPopupOpened()
    {
        try
        {
            _widget.OnPopupOpened();
        }
        catch (Exception ex)
        {
            Logger.Error($"Widget '{_widget.Id}' failed in OnPopupOpened.", ex);
        }
    }

    public void SafeNotifyPopupClosed()
    {
        try
        {
            _widget.OnPopupClosed();
        }
        catch (Exception ex)
        {
            Logger.Error($"Widget '{_widget.Id}' failed in OnPopupClosed.", ex);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _widget.Updated -= OnWidgetUpdated;
        try
        {
            _widget.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Error($"Widget '{_widget.Id}' failed during Dispose.", ex);
        }
    }
}

/// <summary>
/// Lazy-loading widget registry and lifecycle manager.
/// Widgets are only instantiated when enabled in config.EnabledWidgets.
/// </summary>
public sealed class WidgetManager : IDisposable
{
    private readonly Dictionary<string, WidgetDescriptor> _descriptors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WidgetDescriptor> _orderedDescriptors = [];
    private readonly Dictionary<string, DockWidgetSlot> _activeSlots = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public IReadOnlyList<WidgetDescriptor> AvailableWidgets => _orderedDescriptors;

    public void Register(WidgetDescriptor descriptor)
    {
        _descriptors[descriptor.Id] = descriptor;
        _orderedDescriptors.RemoveAll(d => d.Id.Equals(descriptor.Id, StringComparison.OrdinalIgnoreCase));
        _orderedDescriptors.Add(descriptor);
    }

    /// <summary>
    /// Synchronizes active lazy-loaded widget slots with the ordered enabled IDs list.
    /// Disposes disabled widgets cleanly and preserves already-loaded enabled widgets.
    /// </summary>
    public List<DockWidgetSlot> SyncEnabledWidgets(IEnumerable<string> enabledIds)
    {
        if (_disposed) return [];

        var desiredOrder = enabledIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && _descriptors.ContainsKey(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var desiredSet = new HashSet<string>(desiredOrder, StringComparer.OrdinalIgnoreCase);

        // Dispose widgets that were turned off
        foreach (var key in _activeSlots.Keys.ToList())
        {
            if (!desiredSet.Contains(key))
            {
                _activeSlots[key].Dispose();
                _activeSlots.Remove(key);
            }
        }

        // Lazy-instantiate newly enabled widgets in exact configured order
        var result = new List<DockWidgetSlot>(desiredOrder.Count);
        foreach (var id in desiredOrder)
        {
            if (!_activeSlots.TryGetValue(id, out var slot))
            {
                try
                {
                    var widget = _descriptors[id].Factory();
                    slot = new DockWidgetSlot(widget);
                    _activeSlots[id] = slot;
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to initialize widget '{id}'.", ex);
                    continue;
                }
            }

            result.Add(slot);
        }

        return result;
    }

    public void SetSuspended(bool suspended)
    {
        if (_disposed) return;
        foreach (var slot in _activeSlots.Values)
        {
            try
            {
                slot.Widget.SetSuspended(suspended);
            }
            catch (Exception ex)
            {
                Logger.Error($"Widget '{slot.Id}' failed in SetSuspended({suspended}).", ex);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var slot in _activeSlots.Values)
        {
            slot.Dispose();
        }
        _activeSlots.Clear();
    }
}
