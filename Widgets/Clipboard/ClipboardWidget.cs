using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using GlassDock.Core;

namespace GlassDock.Widgets.Clipboard;

/// <summary>
/// Liquid-glass Clipboard History widget (320px popup):
/// - Event-driven Win32 AddClipboardFormatListener (0% idle CPU)
/// - 44px tall, 12px radius rounded glass rows with spacing (no divider lines)
/// - Last 15 text entries, click to copy back, Clear action
/// </summary>
public sealed class ClipboardWidget : IWidget
{
    private const int MaxEntries = 15;

    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xCC, 0x22, 0x28, 0x3A));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));

    private sealed record ClipboardEntry(string Text, DateTime CopiedAt);

    private readonly List<ClipboardEntry> _history = [];
    private readonly Border _dockTile;
    private readonly TextBlock _countBadge;

    private HwndSource? _listenerSource;
    private bool _ignoreNextClipboardEvent;
    private StackPanel? _popupListPanel;
    private TextBlock? _popupStatusText;
    private bool _disposed;

    public string Id => "clipboard";
    public string Title => "Clipboard History";
    public ImageSource? Icon => null;
    public string GlanceText { get; private set; } = "Clipboard (0)";

    public event EventHandler? Updated;

    public ClipboardWidget()
    {
        var glyph = new TextBlock
        {
            Text = "\uE77F", // Segoe Fluent Paste
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 20,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _countBadge = new TextBlock
        {
            Text = "0",
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 5, 3)
        };

        var grid = new Grid();
        grid.Children.Add(glyph);
        grid.Children.Add(_countBadge);

        _dockTile = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(12),
            Background = TileBgBrush,
            BorderBrush = TileBorderBrush,
            BorderThickness = new Thickness(1),
            Child = grid
        };

        StartClipboardListener();
        CaptureCurrentClipboardSafe();
    }

    public UIElement CreateDockVisual() => _dockTile;

    private void StartClipboardListener()
    {
        try
        {
            var parameters = new HwndSourceParameters("GlassDock.ClipboardListener")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ParentWindow = new IntPtr(-3)
            };

            _listenerSource = new HwndSource(parameters);
            _listenerSource.AddHook(WndProc);
            NativeMethods.AddClipboardFormatListener(_listenerSource.Handle);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not register clipboard listener: {ex.Message}");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE && !_disposed)
        {
            if (_ignoreNextClipboardEvent)
            {
                _ignoreNextClipboardEvent = false;
                return IntPtr.Zero;
            }
            CaptureCurrentClipboardSafe();
        }
        return IntPtr.Zero;
    }

    private void CaptureCurrentClipboardSafe()
    {
        try
        {
            var data = System.Windows.Clipboard.GetDataObject();
            if (data == null || data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")
                || data.GetDataPresent("CanIncludeInClipboardHistory")) return;
            if (data.GetData(DataFormats.UnicodeText) is not string text || text.Length > 16384) return;
            if (string.IsNullOrWhiteSpace(text)) return;

            _history.RemoveAll(e => e.Text == text);
            _history.Insert(0, new ClipboardEntry(text, DateTime.Now));
            if (_history.Count > MaxEntries) _history.RemoveRange(MaxEntries, _history.Count - MaxEntries);

            UpdateBadge();
            RenderHistoryList();
        }
        catch
        {
            // Clipboard briefly locked.
        }
    }

    public UIElement CreatePopup()
    {
        var root = new StackPanel { Width = 288 }; // 320px popup

        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _popupStatusText = new TextBlock { Text = "Click any row to copy back", VerticalAlignment = VerticalAlignment.Center };
        _popupStatusText.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        var clearBtn = new Button { Content = "Clear", Padding = new Thickness(12, 4, 12, 4), FontSize = 11.5 };
        clearBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        clearBtn.Click += (_, _) =>
        {
            _history.Clear();
            UpdateBadge();
            RenderHistoryList();
        };

        Grid.SetColumn(_popupStatusText, 0);
        Grid.SetColumn(clearBtn, 1);
        topRow.Children.Add(_popupStatusText);
        topRow.Children.Add(clearBtn);
        root.Children.Add(topRow);

        var scroll = new ScrollViewer
        {
            MaxHeight = 290,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _popupListPanel = new StackPanel();
        scroll.Content = _popupListPanel;
        root.Children.Add(scroll);

        RenderHistoryList();
        return root;
    }

    public void OnPopupClosed()
    {
        _popupListPanel = null;
        _popupStatusText = null;
    }

    private void RenderHistoryList()
    {
        if (_popupListPanel is null) return;
        _popupListPanel.Children.Clear();

        if (_history.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No clipboard items yet. Copy any text to capture it here.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 12, 4, 12)
            };
            empty.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
            _popupListPanel.Children.Add(empty);
            return;
        }

        foreach (var entry in _history)
        {
            string preview = entry.Text.Replace("\r", " ").Replace("\n", " ").Trim();
            if (preview.Length > 76) preview = preview[..76] + "…";

            var itemStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var textBlock = new TextBlock
            {
                Text = preview,
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            textBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var timeText = new TextBlock
            {
                Text = entry.CopiedAt.ToString("h:mm tt"),
                Margin = new Thickness(0, 2, 0, 0)
            };
            timeText.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

            itemStack.Children.Add(textBlock);
            itemStack.Children.Add(timeText);

            var btn = new Button { Content = itemStack };
            btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassListRowButtonStyle");
            btn.Click += (_, _) => CopyBack(entry.Text);
            _popupListPanel.Children.Add(btn);
        }
    }

    private void CopyBack(string text)
    {
        try
        {
            _ignoreNextClipboardEvent = true;
            System.Windows.Clipboard.SetText(text);
            if (_popupStatusText is not null) _popupStatusText.Text = "Copied back to clipboard";
        }
        catch (Exception ex)
        {
            _ignoreNextClipboardEvent = false;
            Logger.Warn($"Failed copying item back to clipboard: {ex.Message}");
        }
    }

    private void UpdateBadge()
    {
        _countBadge.Text = _history.Count.ToString();
        GlanceText = $"Clipboard ({_history.Count})";
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_listenerSource is not null)
        {
            try
            {
                NativeMethods.RemoveClipboardFormatListener(_listenerSource.Handle);
                _listenerSource.RemoveHook(WndProc);
                _listenerSource.Dispose();
            }
            catch
            {
                // Ignore.
            }
            _listenerSource = null;
        }
    }
}
