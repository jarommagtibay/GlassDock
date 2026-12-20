using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace GlassDock.Widgets.QuickSettings;

/// <summary>
/// Liquid-glass Quick Settings widget (340px popup):
/// - Rounded glass tile grid (Wi-Fi, Bluetooth, Sound, Display) filling with Accent when active
/// - Custom GlassSliderStyle Volume & Brightness sliders with Segoe Fluent Icons at ends
/// - Battery status footer, zero background polling
/// </summary>
public sealed class QuickSettingsWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xCC, 0x1E, 0x22, 0x2E));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));

    private readonly Dispatcher _dispatcher;
    private readonly Border _dockTile;

    private Slider? _volumeSlider;
    private TextBlock? _volumeValueText;
    private TextBlock? _muteGlyph;
    private StackPanel? _brightnessSection;
    private Slider? _brightnessSlider;
    private TextBlock? _brightnessValueText;
    private Border? _wifiTileBg;
    private TextBlock? _wifiLabel;
    private TextBlock? _wifiGlyph;
    private Border? _btTileBg;
    private TextBlock? _btLabel;
    private TextBlock? _btGlyph;
    private TextBlock? _batteryLabel;
    private bool _suppressSliderEvents;
    private CancellationTokenSource? _brightnessDebounceCts;
    private bool _disposed;

    public string Id => "quicksettings";
    public string Title => "Quick Settings";
    public ImageSource? Icon => null;
    public string GlanceText => "Quick Settings";

    public event EventHandler? Updated;

    public QuickSettingsWidget()
    {
        _dispatcher = Application.Current.Dispatcher;

        var glyph = new TextBlock
        {
            Text = "\uE9E9", // Segoe Fluent Equalizer / Sliders
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 20,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _dockTile = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(12),
            Background = TileBgBrush,
            BorderBrush = TileBorderBrush,
            BorderThickness = new Thickness(1),
            Child = glyph
        };
    }

    public UIElement CreateDockVisual() => _dockTile;

    public UIElement CreatePopup()
    {
        var root = new StackPanel { Width = 308 }; // 308 + 32 padding = 340px popup

        // 1. Rounded Glass Toggle Tile Grid (2x2: Wi-Fi, Bluetooth, Sound, Display)
        var tileGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tileGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tileGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        tileGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var (wifiBtn, wifiBg, wifiText, wifiGlyph) = CreateQuickTile("\uE701", "Wi-Fi", "ms-settings:network-wifi");
        _wifiTileBg = wifiBg;
        _wifiLabel = wifiText;
        _wifiGlyph = wifiGlyph;
        Grid.SetRow(wifiBtn, 0);
        Grid.SetColumn(wifiBtn, 0);

        var (btBtn, btBg, btText, btGlyph) = CreateQuickTile("\uE702", "Bluetooth", "ms-settings:bluetooth");
        _btTileBg = btBg;
        _btLabel = btText;
        _btGlyph = btGlyph;
        Grid.SetRow(btBtn, 0);
        Grid.SetColumn(btBtn, 2);

        var (soundBtn, _, _, _) = CreateQuickTile("\uE767", "Sound Output", "ms-settings:sound");
        Grid.SetRow(soundBtn, 2);
        Grid.SetColumn(soundBtn, 0);

        var (dispBtn, _, _, _) = CreateQuickTile("\uE7F4", "Display", "ms-settings:display");
        Grid.SetRow(dispBtn, 2);
        Grid.SetColumn(dispBtn, 2);

        tileGrid.Children.Add(wifiBtn);
        tileGrid.Children.Add(btBtn);
        tileGrid.Children.Add(soundBtn);
        tileGrid.Children.Add(dispBtn);
        root.Children.Add(tileGrid);

        // 2. Volume Glass Slider Card with Segoe Fluent Icons at ends
        var volCard = CreateCard();
        var volStack = new StackPanel();
        var volHeader = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var volTitle = new TextBlock { Text = "Volume", FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        volTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        _volumeValueText = new TextBlock { Text = "--%" };
        _volumeValueText.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        Grid.SetColumn(volTitle, 0);
        Grid.SetColumn(_volumeValueText, 1);
        volHeader.Children.Add(volTitle);
        volHeader.Children.Add(_volumeValueText);

        var volSliderRow = new Grid();
        volSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        volSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        volSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _muteGlyph = CreateFluentGlyph("\uE993", 15);
        var muteBtn = new Button
        {
            Width = 28,
            Height = 28,
            Margin = new Thickness(0, 0, 8, 0),
            Content = _muteGlyph
        };
        System.Windows.Automation.AutomationProperties.SetName(muteBtn, "Toggle Mute");
        muteBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
        muteBtn.Click += (_, _) =>
        {
            bool muted = QuickSettingsSystemHelper.ToggleMute();
            if (_muteGlyph is not null) _muteGlyph.Text = muted ? "\uE74F" : "\uE993";
        };

        _volumeSlider = new Slider { Minimum = 0, Maximum = 100, IsSnapToTickEnabled = true, TickFrequency = 1 };
        _volumeSlider.SetResourceReference(FrameworkElement.StyleProperty, "GlassSliderStyle");
        System.Windows.Automation.AutomationProperties.SetName(_volumeSlider, "Master Volume");
        _volumeSlider.ValueChanged += (_, e) =>
        {
            if (_suppressSliderEvents) return;
            int val = (int)Math.Round(e.NewValue);
            if (_volumeValueText is not null) _volumeValueText.Text = $"{val}%";
            if (_muteGlyph is not null) _muteGlyph.Text = val == 0 ? "\uE74F" : "\uE993";
            QuickSettingsSystemHelper.SetMasterVolume(val);
        };

        var maxVolGlyph = CreateFluentGlyph("\uE995", 15);
        maxVolGlyph.Margin = new Thickness(8, 0, 0, 0);
        maxVolGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        Grid.SetColumn(muteBtn, 0);
        Grid.SetColumn(_volumeSlider, 1);
        Grid.SetColumn(maxVolGlyph, 2);
        volSliderRow.Children.Add(muteBtn);
        volSliderRow.Children.Add(_volumeSlider);
        volSliderRow.Children.Add(maxVolGlyph);

        volStack.Children.Add(volHeader);
        volStack.Children.Add(volSliderRow);
        volCard.Child = volStack;
        root.Children.Add(volCard);

        // 3. Brightness Glass Slider Card (hidden if unsupported by monitor)
        _brightnessSection = new StackPanel
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var brightCard = CreateCard();
        var brightStack = new StackPanel();
        var brightHeader = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        brightHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        brightHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brightTitle = new TextBlock { Text = "Brightness", FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        brightTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        _brightnessValueText = new TextBlock { Text = "--%" };
        _brightnessValueText.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        Grid.SetColumn(brightTitle, 0);
        Grid.SetColumn(_brightnessValueText, 1);
        brightHeader.Children.Add(brightTitle);
        brightHeader.Children.Add(_brightnessValueText);

        var brightRow = new Grid();
        brightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        brightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        brightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dimGlyph = CreateFluentGlyph("\uEC8A", 14);
        dimGlyph.Margin = new Thickness(2, 0, 10, 0);
        dimGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        _brightnessSlider = new Slider { Minimum = 0, Maximum = 100, IsSnapToTickEnabled = true, TickFrequency = 2 };
        _brightnessSlider.SetResourceReference(FrameworkElement.StyleProperty, "GlassSliderStyle");
        System.Windows.Automation.AutomationProperties.SetName(_brightnessSlider, "Screen Brightness");
        _brightnessSlider.ValueChanged += (_, e) =>
        {
            if (_suppressSliderEvents) return;
            int val = (int)Math.Round(e.NewValue);
            if (_brightnessValueText is not null) _brightnessValueText.Text = $"{val}%";
            ScheduleBrightnessWrite(val);
        };

        var sunGlyph = CreateFluentGlyph("\uE706", 15);
        sunGlyph.Margin = new Thickness(10, 0, 0, 0);
        sunGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        Grid.SetColumn(dimGlyph, 0);
        Grid.SetColumn(_brightnessSlider, 1);
        Grid.SetColumn(sunGlyph, 2);
        brightRow.Children.Add(dimGlyph);
        brightRow.Children.Add(_brightnessSlider);
        brightRow.Children.Add(sunGlyph);

        brightStack.Children.Add(brightHeader);
        brightStack.Children.Add(brightRow);
        brightCard.Child = brightStack;
        _brightnessSection.Children.Add(brightCard);
        root.Children.Add(_brightnessSection);

        // 4. Battery Status Footer
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(2, 12, 0, 0)
        };
        var batIcon = CreateFluentGlyph("\uE83F", 15);
        batIcon.Margin = new Thickness(0, 0, 8, 0);
        batIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        _batteryLabel = new TextBlock { Text = "Checking power...", VerticalAlignment = VerticalAlignment.Center };
        _batteryLabel.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        footer.Children.Add(batIcon);
        footer.Children.Add(_batteryLabel);
        root.Children.Add(footer);

        return root;
    }

    public void OnPopupOpened() => _ = RefreshPopupStateAsync();

    public void OnPopupClosed()
    {
        _brightnessDebounceCts?.Cancel();
        _volumeSlider = null;
        _volumeValueText = null;
        _muteGlyph = null;
        _brightnessSection = null;
        _brightnessSlider = null;
        _brightnessValueText = null;
        _wifiTileBg = null;
        _wifiLabel = null;
        _wifiGlyph = null;
        _btTileBg = null;
        _btLabel = null;
        _btGlyph = null;
        _batteryLabel = null;
    }

    private async Task RefreshPopupStateAsync()
    {
        var volTask = Task.Run(QuickSettingsSystemHelper.GetMasterVolume);
        var netTask = Task.Run(QuickSettingsSystemHelper.GetNetworkStatus);
        var btTask = Task.Run(QuickSettingsSystemHelper.GetBluetoothStatus);
        var batTask = Task.Run(QuickSettingsSystemHelper.GetBatteryStatus);
        var brightTask = QuickSettingsSystemHelper.GetBrightnessAsync();

        var (volPct, muted, _) = await volTask.ConfigureAwait(false);
        var (netOn, netLabel) = await netTask.ConfigureAwait(false);
        var (btOn, btLabel) = await btTask.ConfigureAwait(false);
        var (hasBat, batPct, charging) = await batTask.ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressSliderEvents = true;
            try
            {
                if (_volumeSlider is not null) _volumeSlider.Value = volPct;
                if (_volumeValueText is not null) _volumeValueText.Text = $"{volPct}%";
                if (_muteGlyph is not null) _muteGlyph.Text = (muted || volPct == 0) ? "\uE74F" : "\uE993";

                ApplyTileActiveState(_wifiTileBg, _wifiLabel, _wifiGlyph, netOn, netLabel);
                ApplyTileActiveState(_btTileBg, _btLabel, _btGlyph, btOn, btLabel);

                if (_batteryLabel is not null)
                {
                    _batteryLabel.Text = hasBat
                        ? (charging ? $"Battery {batPct}% · Charging" : $"Battery {batPct}%")
                        : "Plugged In (AC Power)";
                }
            }
            finally
            {
                _suppressSliderEvents = false;
            }
        });

        int? brightness = await brightTask.ConfigureAwait(false);
        if (brightness.HasValue)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                if (_brightnessSection is null || _brightnessSlider is null || _brightnessValueText is null) return;
                _suppressSliderEvents = true;
                try
                {
                    _brightnessSlider.Value = brightness.Value;
                    _brightnessValueText.Text = $"{brightness.Value}%";
                    _brightnessSection.Visibility = Visibility.Visible;
                }
                finally
                {
                    _suppressSliderEvents = false;
                }
            });
        }
    }

    private static void ApplyTileActiveState(Border? bg, TextBlock? label, TextBlock? glyph, bool active, string text)
    {
        if (label is not null) label.Text = text;
        if (bg is not null)
        {
            bg.SetResourceReference(Border.BackgroundProperty, active ? "AccentBrush" : "GlassSubtleFillBrush");
        }
        if (label is not null)
        {
            if (active) label.Foreground = Brushes.White;
            else label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        }
        if (glyph is not null)
        {
            if (active) glyph.Foreground = Brushes.White;
            else glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        }
    }

    private void ScheduleBrightnessWrite(int percent)
    {
        _brightnessDebounceCts?.Cancel();
        _brightnessDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _brightnessDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(140, cts.Token).ConfigureAwait(false);
                await QuickSettingsSystemHelper.SetBrightnessAsync(percent).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Debounced.
            }
        });
    }

    private static Border CreateCard()
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10)
        };
        border.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");
        return border;
    }

    private static (Button TileButton, Border TileBg, TextBlock Label, TextBlock Glyph) CreateQuickTile(
        string glyphCode,
        string initialLabel,
        string settingsUri)
    {
        var glyph = CreateFluentGlyph(glyphCode, 18);
        glyph.HorizontalAlignment = HorizontalAlignment.Left;
        glyph.Margin = new Thickness(0, 0, 0, 6);

        var label = new TextBlock
        {
            Text = initialLabel,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var stack = new StackPanel();
        stack.Children.Add(glyph);
        stack.Children.Add(label);

        var tileBg = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack
        };
        tileBg.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
        tileBg.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");

        var btn = new Button
        {
            Content = tileBg,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        btn.Click += (_, _) => QuickSettingsSystemHelper.OpenWindowsSettings(settingsUri);
        return (btn, tileBg, label, glyph);
    }

    private static TextBlock CreateFluentGlyph(string glyph, double size)
    {
        var tb = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return tb;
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
        _brightnessDebounceCts?.Cancel();
        _brightnessDebounceCts?.Dispose();
        _ = Updated;
    }
}
