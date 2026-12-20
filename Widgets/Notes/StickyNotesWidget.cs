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
    public string PastelKey { get; set; } = "yellow"; // yellow, pink, blue, green
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Liquid-glass Sticky Notes widget:
/// - Pastel-tinted glass notes (yellow, pink, blue, green at 25% tint)
/// - Handwriting-friendly 14pt editor text + 44px rounded glass list rows
/// - Async debounced JSON autosave, zero background polling
/// </summary>
public sealed class StickyNotesWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xD8, 0xD9, 0xA8, 0x26));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly Dictionary<string, (Color Swatch, SolidColorBrush Tint25)> Pastels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["yellow"] = (Color.FromRgb(0xFF, 0xD6, 0x0A), FreezeBrush(Color.FromArgb(0x40, 0xFF, 0xD6, 0x0A))),
        ["pink"] = (Color.FromRgb(0xFF, 0x6B, 0x9E), FreezeBrush(Color.FromArgb(0x40, 0xFF, 0x6B, 0x9E))),
        ["blue"] = (Color.FromRgb(0x38, 0xBD, 0xF8), FreezeBrush(Color.FromArgb(0x40, 0x38, 0xBD, 0xF8))),
        ["green"] = (Color.FromRgb(0x30, 0xD1, 0x58), FreezeBrush(Color.FromArgb(0x40, 0x30, 0xD1, 0x58)))
    };

    private readonly string _notesPath = Path.Combine(Logger.AppDataDirectory, "notes.json");
    private readonly Border _dockTile;
    private readonly TextBlock _badgeText;

    private List<StickyNoteItem> _notes = [];
    private StickyNoteItem? _selectedNote;
    private CancellationTokenSource? _saveDebounceCts;
    private bool _loaded;
    private bool _suppressEditorEvents;
    private bool _disposed;

    private StackPanel? _noteTabsPanel;
    private Border? _noteSurfaceCard;
    private TextBox? _titleBox;
    private TextBox? _bodyBox;
    private TextBlock? _statusText;

    public string Id => "notes";
    public string Title => "Sticky Notes";
    public ImageSource? Icon => null;
    public string GlanceText { get; private set; } = "Sticky Notes";
    public Brush? PopupTintBrush => ResolveSelectedPastelTint();

    public event EventHandler? Updated;

    public StickyNotesWidget()
    {
        var icon = new TextBlock
        {
            Text = "\uE70B", // Segoe Fluent QuickNote
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 20,
            Foreground = Brushes.White,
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

        var root = new StackPanel { Width = 288 }; // 320px popup

        // Top controls: Pastel color dots + New/Delete circular buttons
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var colorPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var kvp in Pastels)
        {
            string key = kvp.Key;
            var swatchBtn = new Button
            {
                Width = 18,
                Height = 18,
                Margin = new Thickness(0, 0, 8, 0),
                Background = FreezeBrush(kvp.Value.Swatch),
                BorderBrush = FreezeBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                ToolTip = $"Tint: {key}",
                Cursor = System.Windows.Input.Cursors.Hand
            };
            swatchBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
            swatchBtn.Background = FreezeBrush(kvp.Value.Swatch);
            swatchBtn.Click += (_, _) =>
            {
                if (_selectedNote is null) return;
                _selectedNote.PastelKey = key;
                ApplyNotePastelVisual();
                Updated?.Invoke(this, EventArgs.Empty);
                ScheduleAutosave();
            };
            colorPanel.Children.Add(swatchBtn);
        }

        var addBtn = CreateGlyphButton("\uE710", "New Note");
        addBtn.Margin = new Thickness(0, 0, 6, 0);
        addBtn.Click += (_, _) => AddNote();

        var delBtn = CreateGlyphButton("\uE74D", "Delete Note");
        delBtn.Click += (_, _) => DeleteCurrentNote();

        Grid.SetColumn(colorPanel, 0);
        Grid.SetColumn(addBtn, 1);
        Grid.SetColumn(delBtn, 2);
        topRow.Children.Add(colorPanel);
        topRow.Children.Add(addBtn);
        topRow.Children.Add(delBtn);
        root.Children.Add(topRow);

        // Pastel-tinted glass note editor card (14pt handwriting-friendly typography)
        _noteSurfaceCard = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        _noteSurfaceCard.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");

        var editorStack = new StackPanel();
        _titleBox = new TextBox
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 6)
        };
        _titleBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        _titleBox.SetResourceReference(TextBox.CaretBrushProperty, "TextPrimaryBrush");
        _titleBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _selectedNote is null) return;
            _selectedNote.Title = _titleBox.Text;
            _selectedNote.UpdatedUtc = DateTime.UtcNow;
            RenderNoteList();
            ScheduleAutosave();
        };

        _bodyBox = new TextBox
        {
            Height = 132,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Segoe Print, Segoe UI Variable Text, Segoe UI"),
            FontSize = 14,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        _bodyBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        _bodyBox.SetResourceReference(TextBox.CaretBrushProperty, "TextPrimaryBrush");
        _bodyBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _selectedNote is null) return;
            _selectedNote.Content = _bodyBox.Text;
            _selectedNote.UpdatedUtc = DateTime.UtcNow;
            ScheduleAutosave();
        };

        editorStack.Children.Add(_titleBox);
        editorStack.Children.Add(_bodyBox);
        _noteSurfaceCard.Child = editorStack;
        root.Children.Add(_noteSurfaceCard);

        // Notes switcher (44px rounded glass rows, no dividers)
        var listScroll = new ScrollViewer { MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _noteTabsPanel = new StackPanel();
        listScroll.Content = _noteTabsPanel;
        root.Children.Add(listScroll);

        _statusText = new TextBlock { Text = "Autosaved", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        _statusText.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
        root.Children.Add(_statusText);

        BindEditorToSelectedNote();
        ApplyNotePastelVisual();
        RenderNoteList();
        return root;
    }

    public void OnPopupClosed()
    {
        _ = SaveNotesNowAsync();
        _noteTabsPanel = null;
        _noteSurfaceCard = null;
        _titleBox = null;
        _bodyBox = null;
        _statusText = null;
    }

    private Brush ResolveSelectedPastelTint()
    {
        string key = _selectedNote?.PastelKey ?? "yellow";
        return Pastels.TryGetValue(key, out var p) ? p.Tint25 : Pastels["yellow"].Tint25;
    }

    private void ApplyNotePastelVisual()
    {
        if (_noteSurfaceCard is not null)
        {
            _noteSurfaceCard.Background = ResolveSelectedPastelTint();
        }
    }

    private async Task LoadNotesAsync()
    {
        try
        {
            if (File.Exists(_notesPath))
            {
                string json = await File.ReadAllTextAsync(_notesPath).ConfigureAwait(false);
                var loaded = JsonSerializer.Deserialize<List<StickyNoteItem>>(json, JsonOptions);
                if (loaded is { Count: > 0 }) _notes = loaded;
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
            ApplyNotePastelVisual();
            RenderNoteList();
        });
    }

    private void EnsureAtLeastOneNote()
    {
        if (_notes.Count == 0)
        {
            _notes.Add(new StickyNoteItem { Title = "Note 1", Content = string.Empty, PastelKey = "yellow" });
        }
        _selectedNote ??= _notes[0];
    }

    private void AddNote()
    {
        string[] keys = ["yellow", "pink", "blue", "green"];
        var note = new StickyNoteItem
        {
            Title = $"Note {_notes.Count + 1}",
            Content = string.Empty,
            PastelKey = keys[_notes.Count % keys.Length]
        };
        _notes.Add(note);
        _selectedNote = note;
        UpdateBadge();
        BindEditorToSelectedNote();
        ApplyNotePastelVisual();
        RenderNoteList();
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
        ApplyNotePastelVisual();
        RenderNoteList();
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

    private void RenderNoteList()
    {
        if (_noteTabsPanel is null) return;
        _noteTabsPanel.Children.Clear();

        foreach (var note in _notes)
        {
            bool selected = ReferenceEquals(note, _selectedNote);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Color dotColor = Pastels.TryGetValue(note.PastelKey ?? "yellow", out var p) ? p.Swatch : Pastels["yellow"].Swatch;
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = FreezeBrush(dotColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };

            var lbl = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(note.Title) ? "Untitled Note" : note.Title.Trim(),
                FontSize = 13,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            Grid.SetColumn(dot, 0);
            Grid.SetColumn(lbl, 1);
            row.Children.Add(dot);
            row.Children.Add(lbl);

            var btn = new Button { Content = row };
            btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassListRowButtonStyle");
            btn.Click += (_, _) =>
            {
                _selectedNote = note;
                BindEditorToSelectedNote();
                ApplyNotePastelVisual();
                RenderNoteList();
                Updated?.Invoke(this, EventArgs.Empty);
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

    private static Button CreateGlyphButton(string glyph, string name)
    {
        var btn = new Button
        {
            Width = 30,
            Height = 30,
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                FontSize = 13
            }
        };
        System.Windows.Automation.AutomationProperties.SetName(btn, name);
        btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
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
