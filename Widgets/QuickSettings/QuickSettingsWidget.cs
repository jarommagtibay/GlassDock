using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace GlassDock.Widgets.QuickSettings;

/// <summary>
/// Quick Settings widget: master volume slider (Core Audio), WMI brightness slider
/// (auto-hidden when unsupported), Wi-Fi & Bluetooth status links, and battery percentage.
/// Runs zero background timers — refreshes asynchronously only when popup opens.
/// </summary>
public sealed class QuickSettingsWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xD8, 0x26, 0x28, 0x36));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardBgBrush = FreezeBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80));
    private static readonly SolidColorBrush ActivePillBrush = FreezeBrush(Color.FromArgb(0x38, 0x3B, 0x82, 0xF6));

    private readonly Dispatcher _dispatcher;
    private readonly Border _dockTile;

    private Slider? _volumeSlider;
    private TextBlock? _volumeValueText;
    private Button? _muteBtn;
    private StackPanel? _brightnessSection;
    private Slider? _brightnessSlider;
    private TextBlock? _brightnessValueText;
    private TextBlock? _wifiLabel;
    private TextBlock? _btLabel;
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
            Text = "⚙",
            FontSize = 22,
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
        var root = new StackPanel { Width = 290 };

        // 1. Volume Control Card
        var volCard = CreateCard();
        var volStack = new StackPanel();

        var volHeader = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _muteBtn = new Button
        {
            Content = "🔊",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 14,
            Cursor = System.Windows.Input.Cursors.Hand,
            Padding = new Thickness(0, 0, 6, 0)
        };
        _muteBtn.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
        _muteBtn.Click += (_, _) =>
        {
            bool muted = QuickSettingsSystemHelper.ToggleMute();
            _muteBtn.Content = muted ? "🔇" : "🔊";
        };

        var volTitle = new TextBlock
        {
            Text = "Volume",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        volTitle.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        _volumeValueText = new TextBlock
        {
            Text = "--%",
            FontSize = 12,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center
        };
        _volumeValueText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        Grid.SetColumn(_muteBtn, 0);
        Grid.SetColumn(volTitle, 1);
        Grid.SetColumn(_volumeValueText, 2);
        volHeader.Children.Add(_muteBtn);
        volHeader.Children.Add(volTitle);
        volHeader.Children.Add(_volumeValueText);

        _volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            IsSnapToTickEnabled = true,
            TickFrequency = 1
        };
        _volumeSlider.ValueChanged += (_, e) =>
        {
            if (_suppressSliderEvents) return;
            int val = (int)Math.Round(e.NewValue);
            if (_volumeValueText is not null) _volumeValueText.Text = $"{val}%";
            if (_muteBtn is not null) _muteBtn.Content = val == 0 ? "🔇" : "🔊";
            QuickSettingsSystemHelper.SetMasterVolume(val);
        };

        volStack.Children.Add(volHeader);
        volStack.Children.Add(_volumeSlider);
        volCard.Child = volStack;
        root.Children.Add(volCard);

        // 2. Brightness Card (hidden by default; shown automatically only if WMI reports brightness support)
        _brightnessSection = new StackPanel
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var brightCard = CreateCard();
        var brightStack = new StackPanel();
        var brightHeader = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        brightHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        brightHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brightTitle = new TextBlock { Text = "☀  Brightness", FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        brightTitle.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        _brightnessValueText = new TextBlock { Text = "--%", FontSize = 12, Opacity = 0.72 };
        _brightnessValueText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        Grid.SetColumn(brightTitle, 0);
        Grid.SetColumn(_brightnessValueText, 1);
        brightHeader.Children.Add(brightTitle);
        brightHeader.Children.Add(_brightnessValueText);

        _brightnessSlider = new Slider { Minimum = 0, Maximum = 100, IsSnapToTickEnabled = true, TickFrequency = 2 };
        _brightnessSlider.ValueChanged += (_, e) =>
        {
            if (_suppressSliderEvents) return;
            int val = (int)Math.Round(e.NewValue);
            if (_brightnessValueText is not null) _brightnessValueText.Text = $"{val}%";
            ScheduleBrightnessWrite(val);
        };

        brightStack.Children.Add(brightHeader);
        brightStack.Children.Add(_brightnessSlider);
        brightCard.Child = brightStack;
        _brightnessSection.Children.Add(brightCard);
        root.Children.Add(_brightnessSection);

        // 3. Wi-Fi & Bluetooth status pills with Windows Settings links
        var toggleGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        toggleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        toggleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var (wifiBtn, wifiText) = CreateStatusTile("📶", "Wi-Fi", "ms-settings:network-wifi");
        _wifiLabel = wifiText;
        Grid.SetColumn(wifiBtn, 0);

        var (btBtn, btText) = CreateStatusTile("ᛒ", "Bluetooth", "ms-settings:bluetooth");
        _btLabel = btText;
        Grid.SetColumn(btBtn, 2);

        toggleGrid.Children.Add(wifiBtn);
        toggleGrid.Children.Add(btBtn);
        root.Children.Add(toggleGrid);

        // 4. Battery & Sound Settings footer row
        var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _batteryLabel = new TextBlock
        {
            Text = "⚡ Power",
            FontSize = 12,
            Opacity = 0.82,
            VerticalAlignment = VerticalAlignment.Center
        };
        _batteryLabel.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        var soundLink = new Button
        {
            Content = "Sound Settings ›",
            FontSize = 11.5,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Opacity = 0.78,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        soundLink.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
        soundLink.Click += (_, _) => QuickSettingsSystemHelper.OpenWindowsSettings("ms-settings:sound");

        Grid.SetColumn(_batteryLabel, 0);
        Grid.SetColumn(soundLink, 1);
        footer.Children.Add(_batteryLabel);
        footer.Children.Add(soundLink);
        root.Children.Add(footer);

        return root;
    }

    public void OnPopupOpened()
    {
        _ = RefreshPopupStateAsync();
    }

    public void OnPopupClosed()
    {
        _brightnessDebounceCts?.Cancel();
        _volumeSlider = null;
        _volumeValueText = null;
        _muteBtn = null;
        _brightnessSection = null;
        _brightnessSlider = null;
        _brightnessValueText = null;
        _wifiLabel = null;
        _btLabel = null;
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
        var (_, netLabel) = await netTask.ConfigureAwait(false);
        var (_, btLabel) = await btTask.ConfigureAwait(false);
        var (hasBat, batPct, charging) = await batTask.ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressSliderEvents = true;
            try
            {
                if (_volumeSlider is not null) _volumeSlider.Value = volPct;
                if (_volumeValueText is not null) _volumeValueText.Text = $"{volPct}%";
                if (_muteBtn is not null) _muteBtn.Content = (muted || volPct == 0) ? "🔇" : "🔊";
                if (_wifiLabel is not null) _wifiLabel.Text = netLabel;
                if (_btLabel is not null) _btLabel.Text = btLabel;
                if (_batteryLabel is not null)
                {
                    _batteryLabel.Text = hasBat
                        ? (charging ? $"⚡ {batPct}% · Charging" : $"🔋 {batPct}%")
                        : "🔌 Plugged In (AC)";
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
                // Superseded by newer slider movement.
            }
        });
    }

    private static Border CreateCard() => new()
    {
        Background = CardBgBrush,
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(12, 10, 12, 10)
    };

    private static (Button TileButton, TextBlock Label) CreateStatusTile(string glyph, string initialLabel, string settingsUri)
    {
        var stack = new StackPanel();
        var icon = new TextBlock { Text = glyph, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        var label = new TextBlock
        {
            Text = initialLabel,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        var hint = new TextBlock { Text = "Open Settings ›", FontSize = 10, Opacity = 0.55, Margin = new Thickness(0, 2, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        stack.Children.Add(icon);
        stack.Children.Add(label);
        stack.Children.Add(hint);

        var btn = new Button
        {
            Content = stack,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 8, 10, 8),
            Background = ActivePillBrush,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        btn.Click += (_, _) => QuickSettingsSystemHelper.OpenWindowsSettings(settingsUri);
        return (btn, label);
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
