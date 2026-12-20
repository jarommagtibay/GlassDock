using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Services;
using Microsoft.Win32;

namespace GlassDock.Views;

/// <summary>
/// Liquid-glass Settings window with General, Appearance (including Live Dock Preview),
/// Widgets, and Apps sections. Applies changes live and saves asynchronously to config.json.
/// </summary>
public partial class SettingsWindow : Window
{
    private static readonly (string Name, string Hex)[] AccentPresets =
    [
        ("Windows", ""),
        ("Blue", "#0A84FF"),
        ("Indigo", "#5E5CE6"),
        ("Pink", "#FF375F"),
        ("Amber", "#FF9F0A"),
        ("Green", "#30D158"),
        ("Teal", "#32ADE6")
    ];

    private readonly DockConfig _config;
    private readonly ConfigService _configService;
    private readonly IReadOnlyList<WidgetDescriptor> _availableWidgets;
    private readonly Action _onSettingsApplied;
    private bool _initializing = true;

    public SettingsWindow(
        DockConfig config,
        ConfigService configService,
        IReadOnlyList<WidgetDescriptor> availableWidgets,
        Action onSettingsApplied)
    {
        _config = config;
        _configService = configService;
        _availableWidgets = availableWidgets;
        _onSettingsApplied = onSettingsApplied;

        InitializeComponent();
        LoadFromConfig();
        _initializing = false;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    private void LoadFromConfig()
    {
        // General
        SelectComboByTag(PositionCombo, _config.Behavior.Position.ToString());
        AutoHideCheck.IsChecked = _config.Behavior.AutoHide;
        AppBarCheck.IsChecked = _config.Behavior.ReserveScreenSpace;
        HideTaskbarCheck.IsChecked = _config.Behavior.HideWindowsTaskbar;
        AllMonitorsCheck.IsChecked = _config.Behavior.ShowOnAllMonitors;
        StartupCheck.IsChecked = StartupService.IsEnabled() || _config.Behavior.LaunchAtStartup;

        // Appearance
        SelectComboByTag(ThemeCombo, _config.Appearance.Theme.ToString());
        SelectComboByTag(GlassQualityCombo, _config.Appearance.GlassQuality.ToString());
        UniformPlatesCheck.IsChecked = _config.Appearance.UniformIconPlates;
        ReducedTransparencyCheck.IsChecked = _config.Appearance.ReducedTransparency;
        BlurSlider.Value = _config.Appearance.BlurStrength;
        TintSlider.Value = _config.Appearance.TintStrength;
        IconSizeSlider.Value = _config.Appearance.IconSize;
        MagSlider.Value = _config.Appearance.MagnificationScale;
        CornerSlider.Value = _config.Appearance.CornerRadius;
        MarginSlider.Value = _config.Appearance.ScreenEdgeMargin;
        UpdateSliderLabels();
        RenderAccentSwatches();
        UpdateLiveDockPreview();

        // Widgets
        Clock24HrCheck.IsChecked = _config.Widgets.Use24HourClock;
        FahrenheitCheck.IsChecked = _config.Widgets.UseFahrenheit;
        WeatherLocationBox.Text = _config.Widgets.WeatherLocation;
        SpotifyClientIdBox.Text = _config.Widgets.SpotifyClientId;
        RenderWidgetsList();

        // Apps
        RenderPinnedAppsList();
    }

    private void RenderAccentSwatches()
    {
        AccentSwatchesPanel.Children.Clear();
        foreach (var preset in AccentPresets)
        {
            Color c = string.IsNullOrEmpty(preset.Hex)
                ? GlassWindowHelper.GetWindowsAccentColor()
                : (Color)ColorConverter.ConvertFromString(preset.Hex);

            bool selected = string.Equals(_config.Appearance.CustomAccentHex ?? "", preset.Hex, StringComparison.OrdinalIgnoreCase);

            var swatch = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = preset.Name == "Windows" ? "Follow Windows Accent" : preset.Name,
                Style = (Style)Application.Current.Resources["GlassCircleButtonStyle"],
                Background = new SolidColorBrush(c),
                BorderThickness = new Thickness(selected ? 2.5 : 1),
                BorderBrush = selected ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF))
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, $"Accent color {preset.Name}");

            string hex = preset.Hex;
            swatch.Click += async (_, _) =>
            {
                _config.Appearance.CustomAccentHex = hex;
                RenderAccentSwatches();
                await SaveAndNotifyAsync();
                UpdateLiveDockPreview();
            };
            AccentSwatchesPanel.Children.Add(swatch);
        }
    }

    private void UpdateLiveDockPreview()
    {
        LivePreviewDock.CornerRadius = new CornerRadius(Math.Clamp(_config.Appearance.CornerRadius * 0.85, 8, 24));
        LivePreviewIconsPanel.Children.Clear();

        double size = Math.Clamp(_config.Appearance.IconSize * 0.68, 24, 40);
        string[] glyphs = ["\uE8B7", "\uE774", "\uE756", "\uEC4F", "\uE823"];
        Color[] hues =
        [
            Color.FromRgb(0x38, 0xBD, 0xF8),
            Color.FromRgb(0x0A, 0x84, 0xFF),
            Color.FromRgb(0x30, 0xD1, 0x58),
            Color.FromRgb(0xFF, 0x37, 0x5F),
            Color.FromRgb(0xFF, 0x9F, 0x0A)
        ];

        for (int i = 0; i < glyphs.Length; i++)
        {
            var stack = new StackPanel { Margin = new Thickness(3, 0, 3, 0), HorizontalAlignment = HorizontalAlignment.Center };

            var iconBox = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(_config.Appearance.UniformIconPlates ? 1 : 0),
                Child = new TextBlock
                {
                    Text = glyphs[i],
                    FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                    FontSize = size * 0.52,
                    Foreground = new SolidColorBrush(hues[i]),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            if (_config.Appearance.UniformIconPlates)
            {
                iconBox.SetResourceReference(Border.BackgroundProperty, "IconPlateFillBrush");
                iconBox.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");
            }

            var dot = new Ellipse
            {
                Width = 3.5,
                Height = 3.5,
                Margin = new Thickness(0, 3, 0, 0),
                Opacity = i < 2 ? 1.0 : 0.0
            };
            dot.SetResourceReference(Shape.FillProperty, "RunningDotBrush");

            stack.Children.Add(iconBox);
            stack.Children.Add(dot);
            LivePreviewIconsPanel.Children.Add(stack);

            if (i == 2)
            {
                var sep = new Border { Width = 1, Height = size * 0.65, Margin = new Thickness(5, 0, 5, 4) };
                sep.SetResourceReference(Border.BackgroundProperty, "SeparatorBrush");
                LivePreviewIconsPanel.Children.Add(sep);
            }
        }
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnSectionChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        GeneralSection.Visibility = TabGeneral.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AppearanceSection.Visibility = TabAppearance.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WidgetsSection.Visibility = TabWidgets.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AppsSection.Visibility = TabApps.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        SectionTitleText.Text = TabGeneral.IsChecked == true ? "General"
            : TabAppearance.IsChecked == true ? "Appearance"
            : TabWidgets.IsChecked == true ? "Widgets"
            : "Pinned Apps";
    }

    private async void OnGeneralChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        if (PositionCombo.SelectedItem is ComboBoxItem { Tag: string posStr }
            && Enum.TryParse<DockPosition>(posStr, out var pos))
        {
            _config.Behavior.Position = pos;
        }

        bool autoHide = AutoHideCheck.IsChecked == true;
        bool appBar = AppBarCheck.IsChecked == true;
        if (ReferenceEquals(sender, AutoHideCheck) && autoHide)
        {
            appBar = false;
            AppBarCheck.IsChecked = false;
        }
        else if (ReferenceEquals(sender, AppBarCheck) && appBar)
        {
            autoHide = false;
            AutoHideCheck.IsChecked = false;
        }

        _config.Behavior.AutoHide = autoHide;
        _config.Behavior.ReserveScreenSpace = appBar;
        _config.Behavior.HideWindowsTaskbar = HideTaskbarCheck.IsChecked == true;
        _config.Behavior.ShowOnAllMonitors = AllMonitorsCheck.IsChecked == true;

        await SaveAndNotifyAsync();
    }

    private async void OnStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool enabled = StartupCheck.IsChecked == true;
        _config.Behavior.LaunchAtStartup = enabled;
        StartupService.SetEnabled(enabled);
        await SaveAndNotifyAsync();
    }

    private async void OnAppearanceChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        if (ThemeCombo.SelectedItem is ComboBoxItem { Tag: string themeStr }
            && Enum.TryParse<ThemeMode>(themeStr, out var mode))
        {
            _config.Appearance.Theme = mode;
        }

        if (GlassQualityCombo.SelectedItem is ComboBoxItem { Tag: string qualStr }
            && Enum.TryParse<GlassQuality>(qualStr, out var quality))
        {
            _config.Appearance.GlassQuality = quality;
        }

        _config.Appearance.UniformIconPlates = UniformPlatesCheck.IsChecked == true;
        _config.Appearance.ReducedTransparency = ReducedTransparencyCheck.IsChecked == true;

        await SaveAndNotifyAsync();
        UpdateLiveDockPreview();
    }

    private async void OnAppearanceSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;

        _config.Appearance.BlurStrength = Math.Round(BlurSlider.Value, 2);
        _config.Appearance.TintStrength = Math.Round(TintSlider.Value, 2);
        _config.Appearance.IconSize = Math.Round(IconSizeSlider.Value);
        _config.Appearance.MagnificationScale = Math.Round(MagSlider.Value, 2);
        _config.Appearance.CornerRadius = Math.Round(CornerSlider.Value);
        _config.Appearance.ScreenEdgeMargin = Math.Round(MarginSlider.Value);
        UpdateSliderLabels();

        await SaveAndNotifyAsync();
        UpdateLiveDockPreview();
    }

    private async void OnWidgetPrefsChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.Widgets.Use24HourClock = Clock24HrCheck.IsChecked == true;
        _config.Widgets.UseFahrenheit = FahrenheitCheck.IsChecked == true;
        _config.Widgets.WeatherLocation = WeatherLocationBox.Text.Trim();
        _config.Widgets.SpotifyClientId = SpotifyClientIdBox.Text.Trim();
        await SaveAndNotifyAsync();
    }

    private void RenderWidgetsList()
    {
        WidgetsListPanel.Children.Clear();

        var ordered = new List<WidgetDescriptor>();
        foreach (string id in _config.EnabledWidgets)
        {
            var desc = _availableWidgets.FirstOrDefault(w => w.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (desc is not null && !ordered.Contains(desc)) ordered.Add(desc);
        }
        foreach (var desc in _availableWidgets)
        {
            if (!ordered.Contains(desc)) ordered.Add(desc);
        }

        var circleStyle = (Style)Application.Current.Resources["GlassCircleButtonStyle"];
        var toggleStyle = (Style)Application.Current.Resources["GlassToggleSwitchStyle"];

        foreach (var desc in ordered)
        {
            bool isEnabled = _config.EnabledWidgets.Any(id => id.Equals(desc.Id, StringComparison.OrdinalIgnoreCase));

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 6)
            };
            card.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                Content = desc.Title,
                IsChecked = isEnabled,
                Style = toggleStyle,
                Margin = new Thickness(0)
            };
            cb.Click += async (_, _) =>
            {
                if (cb.IsChecked == true)
                {
                    if (!_config.EnabledWidgets.Any(x => x.Equals(desc.Id, StringComparison.OrdinalIgnoreCase)))
                        _config.EnabledWidgets.Add(desc.Id);
                }
                else
                {
                    _config.EnabledWidgets.RemoveAll(x => x.Equals(desc.Id, StringComparison.OrdinalIgnoreCase));
                }
                RenderWidgetsList();
                await SaveAndNotifyAsync();
            };

            var upBtn = new Button { Content = "↑", Width = 28, Height = 28, Margin = new Thickness(10, 0, 4, 0), Style = circleStyle, IsEnabled = isEnabled };
            upBtn.Click += async (_, _) => await MoveWidgetAsync(desc.Id, -1);

            var downBtn = new Button { Content = "↓", Width = 28, Height = 28, Style = circleStyle, IsEnabled = isEnabled };
            downBtn.Click += async (_, _) => await MoveWidgetAsync(desc.Id, +1);

            Grid.SetColumn(cb, 0);
            Grid.SetColumn(upBtn, 1);
            Grid.SetColumn(downBtn, 2);
            row.Children.Add(cb);
            row.Children.Add(upBtn);
            row.Children.Add(downBtn);

            card.Child = row;
            WidgetsListPanel.Children.Add(card);
        }
    }

    private async Task MoveWidgetAsync(string widgetId, int delta)
    {
        int idx = _config.EnabledWidgets.FindIndex(x => x.Equals(widgetId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        int next = idx + delta;
        if (next < 0 || next >= _config.EnabledWidgets.Count) return;

        string item = _config.EnabledWidgets[idx];
        _config.EnabledWidgets.RemoveAt(idx);
        _config.EnabledWidgets.Insert(next, item);

        RenderWidgetsList();
        await SaveAndNotifyAsync();
    }

    private void RenderPinnedAppsList()
    {
        PinnedAppsListPanel.Children.Clear();
        var circleStyle = (Style)Application.Current.Resources["GlassCircleButtonStyle"];
        var secStyle = (Style)Application.Current.Resources["GlassSecondaryButtonStyle"];

        for (int i = 0; i < _config.PinnedApps.Count; i++)
        {
            var app = _config.PinnedApps[i];
            int capturedIndex = i;

            var card = new Border
            {
                MinHeight = 44,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 6)
            };
            card.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var nameBlock = new TextBlock { Text = app.Name, FontSize = 13, FontWeight = FontWeights.SemiBold };
            nameBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var pathBlock = new TextBlock { Text = app.TargetPath, TextTrimming = TextTrimming.CharacterEllipsis };
            pathBlock.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
            textStack.Children.Add(nameBlock);
            textStack.Children.Add(pathBlock);

            var upBtn = new Button { Content = "↑", Width = 28, Height = 28, Margin = new Thickness(6, 0, 4, 0), Style = circleStyle };
            upBtn.Click += async (_, _) => await MovePinnedAppAsync(capturedIndex, -1);

            var downBtn = new Button { Content = "↓", Width = 28, Height = 28, Margin = new Thickness(0, 0, 6, 0), Style = circleStyle };
            downBtn.Click += async (_, _) => await MovePinnedAppAsync(capturedIndex, +1);

            var delBtn = new Button { Content = "Remove", Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5, Style = secStyle };
            delBtn.Click += async (_, _) =>
            {
                _config.PinnedApps.RemoveAt(capturedIndex);
                RenderPinnedAppsList();
                await SaveAndNotifyAsync();
            };

            Grid.SetColumn(textStack, 0);
            Grid.SetColumn(upBtn, 1);
            Grid.SetColumn(downBtn, 2);
            Grid.SetColumn(delBtn, 3);
            row.Children.Add(textStack);
            row.Children.Add(upBtn);
            row.Children.Add(downBtn);
            row.Children.Add(delBtn);

            card.Child = row;
            PinnedAppsListPanel.Children.Add(card);
        }
    }

    private async Task MovePinnedAppAsync(int index, int delta)
    {
        int next = index + delta;
        if (index < 0 || next < 0 || next >= _config.PinnedApps.Count) return;

        var item = _config.PinnedApps[index];
        _config.PinnedApps.RemoveAt(index);
        _config.PinnedApps.Insert(next, item);

        RenderPinnedAppsList();
        await SaveAndNotifyAsync();
    }

    private async void OnAddPinnedAppClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose an application or shortcut to pin",
            Filter = "Apps & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        string path = dlg.FileName;
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        _config.PinnedApps.Add(new PinnedAppConfig
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = string.IsNullOrWhiteSpace(name) ? path : name,
            TargetPath = path
        });

        RenderPinnedAppsList();
        await SaveAndNotifyAsync();
    }

    private void UpdateSliderLabels()
    {
        BlurValueText.Text = $"{Math.Round(BlurSlider.Value * 100)}%";
        TintValueText.Text = $"{Math.Round(TintSlider.Value * 100)}%";
        IconSizeValueText.Text = $"{Math.Round(IconSizeSlider.Value)} px";
        MagValueText.Text = $"{MagSlider.Value:F2}×";
        CornerValueText.Text = $"{Math.Round(CornerSlider.Value)} px";
        MarginValueText.Text = $"{Math.Round(MarginSlider.Value)} px";
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private async Task SaveAndNotifyAsync()
    {
        try
        {
            await _configService.SaveAsync(_config);
            _onSettingsApplied();
        }
        catch (Exception ex)
        {
            Logger.Error("Failed applying settings.", ex);
        }
    }
}
