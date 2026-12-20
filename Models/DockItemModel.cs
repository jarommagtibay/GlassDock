using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace GlassDock.Models;

public enum DockItemKind
{
    PinnedApp,
    RunningApp,
    SystemStack,
    Widget
}

public sealed class DockItemModel : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private bool _isRunning;
    private bool _isPinned;
    private int _badgeCount;
    private string _name = string.Empty;

    public int BadgeCount
    {
        get => _badgeCount;
        set
        {
            if (_badgeCount != value)
            {
                _badgeCount = Math.Max(0, value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasBadge));
            }
        }
    }

    public bool HasBadge => _badgeCount > 0;

    public string Id { get; init; } = string.Empty;
    public DockItemKind Kind { get; set; } = DockItemKind.PinnedApp;
    public string TargetPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
    public string? IconPath { get; set; }
    public bool IsUwp { get; set; }

    public int ProcessId { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public List<IntPtr> WindowHandles { get; } = [];
    public IntPtr ActiveWindowHandle { get; set; }

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned != value)
            {
                _isPinned = value;
                OnPropertyChanged();
            }
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
            }
        }
    }

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (!ReferenceEquals(_icon, value))
            {
                _icon = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (_isRunning != value)
            {
                _isRunning = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
