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

public sealed record AppWindowEntry(
    IntPtr Handle,
    string Title,
    bool IsFocused,
    string ClassName = "",
    string ProcessName = "",
    int Width = 0,
    int Height = 0,
    string PassedRules = "",
    bool IsElevated = false,
    string IntegrityLevel = "Unknown");

public sealed class DockItemModel : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private bool _isRunning;
    private bool _isPinned;
    private bool _isFocused;
    private bool _isPopupOpen;
    private bool _isPressed;
    private bool _isLaunching;
    private bool _isTargetMissing;
    private int _badgeCount;
    private int _windowCount;
    private string _name = string.Empty;

    public string Id { get; init; } = string.Empty;
    public DockItemKind Kind { get; set; } = DockItemKind.PinnedApp;
    public DockItemType ItemType { get; set; } = DockItemType.ClassicApp;
    public string TargetPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? IconPath { get; set; }
    public string? CustomIcon { get; set; }
    public bool RunAsAdmin { get; set; }
    public bool OpenNewInstance { get; set; }
    public bool IsUwp { get; set; }

    public int ProcessId { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public List<IntPtr> WindowHandles { get; } = [];
    public List<AppWindowEntry> Windows { get; } = [];
    public IntPtr ActiveWindowHandle { get; set; }

    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TooltipLabel));
            }
        }
    }

    public string TooltipLabel => _isTargetMissing ? "Can't find this app" : _name;

    public string TypeCaption => ItemType switch
    {
        DockItemType.StoreApp => "Store app",
        DockItemType.Folder => "Folder",
        DockItemType.File => "File",
        DockItemType.Website => "Website",
        DockItemType.ShellTarget => "Windows setting",
        _ => "App"
    };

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
                OnPropertyChanged(nameof(Dot1Visible));
                OnPropertyChanged(nameof(Dot2Visible));
                OnPropertyChanged(nameof(Dot3Visible));
            }
        }
    }

    public int WindowCount
    {
        get => _windowCount;
        set
        {
            if (_windowCount != value)
            {
                _windowCount = Math.Max(0, value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(Dot1Visible));
                OnPropertyChanged(nameof(Dot2Visible));
                OnPropertyChanged(nameof(Dot3Visible));
            }
        }
    }

    public bool Dot1Visible => _isRunning && _windowCount >= 1;
    public bool Dot2Visible => _isRunning && _windowCount >= 2;
    public bool Dot3Visible => _isRunning && _windowCount >= 3;

    public bool IsFocused
    {
        get => _isFocused;
        set
        {
            if (_isFocused != value)
            {
                _isFocused = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSelected));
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

    public bool IsLaunching
    {
        get => _isLaunching;
        set
        {
            if (_isLaunching != value)
            {
                _isLaunching = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSelected));
            }
        }
    }

    public bool IsSelected => _isFocused || _isPopupOpen || _isPressed || _isLaunching;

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

    public bool IsTargetMissing
    {
        get => _isTargetMissing;
        set
        {
            if (_isTargetMissing != value)
            {
                _isTargetMissing = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TooltipLabel));
            }
        }
    }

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

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
