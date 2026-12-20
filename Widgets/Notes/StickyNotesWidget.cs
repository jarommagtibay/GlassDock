using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassDock.Core;

namespace GlassDock.Widgets.Notes;

public sealed class StickyNoteItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Quick Note";
    public string Content { get; set; } = string.Empty;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Multi-note Sticky Notes widget autosaved asynchronously to %AppData%\GlassDock\notes.json.
/// Runs zero background timers or polling.
/// </summary>
public sealed class StickyNotesWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xE0, 0xE6, 0xB8, 0x2E));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardBgBrush = FreezeBrush(Color.FromArgb(0x20, 0x80, 0x80, 0x80));
    private static readonly SolidColorBrush SelectedTabBrush = FreezeBrush(Color.FromArgb(0x40, 0xF5, 0x9E, 0x0B));
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _notesPath = Path.Combine(Logger.AppDataDirectory, "notes.json");
    private readonly Border _dockTile;
    private readonly TextBlock _badgeText;

    private List<StickyNoteItem> _notes = [];
    private StickyNoteItem? _selectedNote;
    private CancellationTokenSource? _saveDebounceCts;
    private bool _loaded;
    private bool _suppressEditorEvents;
    private bool _disposed;

    // Popup controls
    private StackPanel? _noteTabsPanel;
    private TextBox? _titleBox;
    private TextBox? _bodyBox;
    private TextBlock? _statusText;

    public string Id => "notes";
    public string Title => "Sticky Notes";
    public ImageSource? Icon => null;
    public string GlanceText { get; private set; } = "Sticky Notes";

    public event EventHandler? Updated;

    public StickyNotesWidget()
    {
        var icon = new TextBlock
        {
            Text = "📝",
            FontSize = 21,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _badgeText = new TextBlock
        {
            Text = "1",
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 5, 3)
        };

        var grid = new Grid();
        grid.Children.Add(icon);
        grid.Children.Add(_badgeText);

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

        _ = LoadNotesAsync();
    }

    public UIElement CreateDockVisual() => _dockTile;

    public UIElement CreatePopup()
    {
        EnsureAtLeastOneNote();

        var root = new StackPanel { Width = 324 };

        // Top bar: note switcher + Add/Delete
        var topBar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _noteTabsPanel = new StackPanel { Orientation = Orientation.Horizontal };
        scroll.Content = _noteTabsPanel;

        var addBtn = CreateActionButton("+");
        addBtn.Margin = new Thickness(6, 0, 4, 0);
        addBtn.ToolTip = "New Note";
        addBtn.Click += (_, _) => AddNote();

        var delBtn = CreateActionButton("✕");
        delBtn.ToolTip = "Delete Note";
        delBtn.Click += (_, _) => DeleteCurrentNote();

        Grid.SetColumn(scroll, 0);
        Grid.SetColumn(addBtn, 1);
        Grid.SetColumn(delBtn, 2);
        topBar.Children.Add(scroll);
        topBar.Children.Add(addBtn);
        topBar.Children.Add(delBtn);
        root.Children.Add(topBar);

        // Title input
        _titleBox = new TextBox
        {
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Background = CardBgBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 8)
        };
        _titleBox.SetResourceReference(TextBox.ForegroundProperty, "TooltipForegroundBrush");
        _titleBox.SetResourceReference(TextBox.CaretBrushProperty, "TooltipForegroundBrush");
        _titleBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _selectedNote is null) return;
            _selectedNote.Title = _titleBox.Text;
            _selectedNote.UpdatedUtc = DateTime.UtcNow;
            RenderNoteTabs();
            ScheduleAutosave();
        };
        root.Children.Add(_titleBox);

        // Body editor
        _bodyBox = new TextBox
        {
            Height = 168,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontSize = 12.5,
            Background = CardBgBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 8, 10, 8)
        };
        _bodyBox.SetResourceReference(TextBox.ForegroundProperty, "TooltipForegroundBrush");
        _bodyBox.SetResourceReference(TextBox.CaretBrushProperty, "TooltipForegroundBrush");
        _bodyBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _selectedNote is null) return;
            _selectedNote.Content = _bodyBox.Text;
            _selectedNote.UpdatedUtc = DateTime.UtcNow;
            ScheduleAutosave();
        };
        root.Children.Add(_bodyBox);

        _statusText = new TextBlock
        {
            Text = "Autosaved",
            FontSize = 10.5,
            Opacity = 0.55,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0)
        };
        _statusText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");
        root.Children.Add(_statusText);

        BindEditorToSelectedNote();
        RenderNoteTabs();
        return root;
    }

    public void OnPopupClosed()
    {
        _ = SaveNotesNowAsync();
        _noteTabsPanel = null;
        _titleBox = null;
        _bodyBox = null;
        _statusText = null;
    }

    private async Task LoadNotesAsync()
    {
        try
        {
            if (File.Exists(_notesPath))
            {
                string json = await File.ReadAllTextAsync(_notesPath).ConfigureAwait(false);
                var loaded = JsonSerializer.Deserialize<List<StickyNoteItem>>(json, JsonOptions);
                if (loaded is { Count: > 0 })
                {
                    _notes = loaded;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed loading sticky notes: {ex.Message}");
        }

        _loaded = true;
        EnsureAtLeastOneNote();

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            UpdateBadge();
            BindEditorToSelectedNote();
            RenderNoteTabs();
        });
    }

    private void EnsureAtLeastOneNote()
    {
        if (_notes.Count == 0)
        {
            _notes.Add(new StickyNoteItem { Title = "Note 1", Content = string.Empty });
        }
        _selectedNote ??= _notes[0];
    }

    private void AddNote()
    {
        var note = new StickyNoteItem { Title = $"Note {_notes.Count + 1}", Content = string.Empty };
        _notes.Add(note);
        _selectedNote = note;
        UpdateBadge();
        BindEditorToSelectedNote();
        RenderNoteTabs();
        ScheduleAutosave();
    }

    private void DeleteCurrentNote()
    {
        if (_selectedNote is null) return;
        _notes.Remove(_selectedNote);
        EnsureAtLeastOneNote();
        _selectedNote = _notes[0];
        UpdateBadge();
        BindEditorToSelectedNote();
        RenderNoteTabs();
        ScheduleAutosave();
    }

    private void BindEditorToSelectedNote()
    {
        if (_titleBox is null || _bodyBox is null || _selectedNote is null) return;

        _suppressEditorEvents = true;
        try
        {
            _titleBox.Text = _selectedNote.Title;
            _bodyBox.Text = _selectedNote.Content;
        }
        finally
        {
            _suppressEditorEvents = false;
        }
    }

    private void RenderNoteTabs()
    {
        if (_noteTabsPanel is null) return;
        _noteTabsPanel.Children.Clear();

        foreach (var note in _notes)
        {
            bool selected = ReferenceEquals(note, _selectedNote);
            string label = string.IsNullOrWhiteSpace(note.Title) ? "Untitled" : note.Title.Trim();
            if (label.Length > 14) label = label[..14] + "…";

            var btn = new Button
            {
                Content = label,
                Margin = new Thickness(0, 0, 4, 0),
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 11.5,
                Background = selected ? SelectedTabBrush : CardBgBrush,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btn.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
            btn.Click += (_, _) =>
            {
                _selectedNote = note;
                BindEditorToSelectedNote();
                RenderNoteTabs();
            };
            _noteTabsPanel.Children.Add(btn);
        }
    }

    private void UpdateBadge()
    {
        _badgeText.Text = _notes.Count.ToString();
        GlanceText = $"Sticky Notes ({_notes.Count})";
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void ScheduleAutosave()
    {
        if (_statusText is not null) _statusText.Text = "Saving...";

        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _saveDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, cts.Token).ConfigureAwait(false);
                await SaveNotesNowAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Debounced.
            }
        });
    }

    private async Task SaveNotesNowAsync(CancellationToken cancellationToken = default)
    {
        if (!_loaded) return;

        try
        {
            Directory.CreateDirectory(Logger.AppDataDirectory);
            string json = JsonSerializer.Serialize(_notes, JsonOptions);
            string temp = _notesPath + ".tmp";
            await File.WriteAllTextAsync(temp, json, cancellationToken).ConfigureAwait(false);
            File.Move(temp, _notesPath, overwrite: true);

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                if (_statusText is not null) _statusText.Text = "Autosaved";
            });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed autosaving sticky notes: {ex.Message}");
        }
    }

    private static Button CreateActionButton(string text)
    {
        var btn = new Button
        {
            Content = text,
            Width = 26,
            Height = 26,
            Background = CardBgBrush,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        btn.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
        return btn;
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
        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
    }
}
