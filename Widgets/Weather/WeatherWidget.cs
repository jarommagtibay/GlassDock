using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Widgets.Weather;

/// <summary>
/// Weather widget powered by Open-Meteo (no API key required).
/// Supports configured location or automatic IP geolocation, displays live temperature
/// on the dock icon, shows a 3-day forecast popup, and refreshes asynchronously every 30 min.
/// </summary>
public sealed class WeatherWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xD8, 0x1E, 0x35, 0x52));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardBgBrush = FreezeBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80));

    private readonly DockConfig _config;
    private readonly Dispatcher _dispatcher;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _refreshTimer;

    private readonly Border _dockTile;
    private readonly TextBlock _dockGlyphText;
    private readonly TextBlock _dockTempText;

    private string _locationName = "Locating...";
    private double? _currentTempC;
    private int _currentWeatherCode = -1;
    private double? _windKmh;
    private List<DayForecast> _forecast = [];
    private DateTime _lastUpdated;
    private bool _isFetching;
    private bool _disposed;

    // Live popup elements
    private TextBlock? _popupLocationText;
    private TextBlock? _popupBigTempText;
    private TextBlock? _popupConditionText;
    private StackPanel? _popupForecastPanel;

    private sealed record DayForecast(string DayLabel, string Glyph, double MaxC, double MinC);

    public string Id => "weather";
    public string Title => "Weather";
    public ImageSource? Icon => null;
    public string GlanceText { get; private set; } = "Weather";

    public event EventHandler? Updated;

    public WeatherWidget(DockConfig config)
    {
        _config = config;
        _dispatcher = Application.Current.Dispatcher;

        _dockGlyphText = new TextBlock
        {
            Text = "⛅",
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        };

        _dockTempText = new TextBlock
        {
            Text = "--°",
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(_dockGlyphText);
        stack.Children.Add(_dockTempText);

        _dockTile = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(12),
            Background = TileBgBrush,
            BorderBrush = TileBorderBrush,
            BorderThickness = new Thickness(1),
            Child = stack
        };

        // Strict 30-minute polling interval
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMinutes(30)
        };
        _refreshTimer.Tick += (_, _) => _ = RefreshWeatherAsync();
        _refreshTimer.Start();

        _ = RefreshWeatherAsync();
    }

    public UIElement CreateDockVisual() => _dockTile;

    public UIElement CreatePopup()
    {
        var root = new StackPanel { Width = 280 };

        var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftInfo = new StackPanel();
        _popupLocationText = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Text = _locationName
        };
        _popupLocationText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        _popupConditionText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.72,
            Margin = new Thickness(0, 2, 0, 0)
        };
        _popupConditionText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        leftInfo.Children.Add(_popupLocationText);
        leftInfo.Children.Add(_popupConditionText);

        _popupBigTempText = new TextBlock
        {
            FontSize = 32,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _popupBigTempText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        Grid.SetColumn(leftInfo, 0);
        Grid.SetColumn(_popupBigTempText, 1);
        header.Children.Add(leftInfo);
        header.Children.Add(_popupBigTempText);
        root.Children.Add(header);

        var forecastCard = new Border
        {
            Background = CardBgBrush,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8)
        };

        _popupForecastPanel = new StackPanel();
        forecastCard.Child = _popupForecastPanel;
        root.Children.Add(forecastCard);

        var refreshBtn = new Button
        {
            Content = "↻ Refresh",
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            Background = CardBgBrush,
            BorderThickness = new Thickness(0),
            FontSize = 11.5,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        refreshBtn.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
        refreshBtn.Click += (_, _) => _ = RefreshWeatherAsync();
        root.Children.Add(refreshBtn);

        UpdatePopupUi();
        return root;
    }

    public void OnPopupOpened()
    {
        UpdatePopupUi();
        if (_currentTempC is null || (DateTime.UtcNow - _lastUpdated) > TimeSpan.FromMinutes(30))
        {
            _ = RefreshWeatherAsync();
        }
    }

    public void OnPopupClosed()
    {
        _popupLocationText = null;
        _popupBigTempText = null;
        _popupConditionText = null;
        _popupForecastPanel = null;
    }

    public async Task RefreshWeatherAsync()
    {
        if (_disposed || _isFetching) return;
        _isFetching = true;

        try
        {
            var coords = await ResolveCoordinatesAsync().ConfigureAwait(false);
            if (coords is null)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    _locationName = "Offline";
                    UpdateAllUi();
                });
                return;
            }

            string latStr = coords.Value.Lat.ToString("F4", CultureInfo.InvariantCulture);
            string lonStr = coords.Value.Lon.ToString("F4", CultureInfo.InvariantCulture);

            string url = $"https://api.open-meteo.com/v1/forecast?latitude={latStr}&longitude={lonStr}"
                       + "&current=temperature_2m,weather_code,wind_speed_10m"
                       + "&daily=weather_code,temperature_2m_max,temperature_2m_min"
                       + "&forecast_days=3&timezone=auto";

            string json = await _http.GetStringAsync(url).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            var current = doc.RootElement.GetProperty("current");
            double tempC = current.GetProperty("temperature_2m").GetDouble();
            int code = current.GetProperty("weather_code").GetInt32();
            double wind = current.TryGetProperty("wind_speed_10m", out var w) ? w.GetDouble() : 0;

            var daily = doc.RootElement.GetProperty("daily");
            var dates = daily.GetProperty("time");
            var codes = daily.GetProperty("weather_code");
            var maxes = daily.GetProperty("temperature_2m_max");
            var mins = daily.GetProperty("temperature_2m_min");

            var list = new List<DayForecast>(3);
            int count = Math.Min(3, dates.GetArrayLength());
            for (int i = 0; i < count; i++)
            {
                string dateStr = dates[i].GetString() ?? "";
                string dayLabel = i == 0
                    ? "Today"
                    : (DateTime.TryParse(dateStr, out var dt) ? dt.ToString("dddd", CultureInfo.CurrentCulture) : dateStr);

                int dCode = codes[i].GetInt32();
                list.Add(new DayForecast(dayLabel, GetWeatherGlyph(dCode), maxes[i].GetDouble(), mins[i].GetDouble()));
            }

            if (_disposed) return;

            await _dispatcher.InvokeAsync(() =>
            {
                _locationName = coords.Value.City;
                _currentTempC = tempC;
                _currentWeatherCode = code;
                _windKmh = wind;
                _forecast = list;
                _lastUpdated = DateTime.UtcNow;
                UpdateAllUi();
            });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Weather refresh failed: {ex.Message}");
        }
        finally
        {
            _isFetching = false;
        }
    }

    private async Task<(double Lat, double Lon, string City)?> ResolveCoordinatesAsync()
    {
        if (_config.Widgets.WeatherLatitude.HasValue && _config.Widgets.WeatherLongitude.HasValue)
        {
            string label = string.IsNullOrWhiteSpace(_config.Widgets.WeatherLocation)
                ? "Custom Location"
                : _config.Widgets.WeatherLocation;
            return (_config.Widgets.WeatherLatitude.Value, _config.Widgets.WeatherLongitude.Value, label);
        }

        // Geocode user-configured city name via Open-Meteo Geocoding API (no key)
        if (!string.IsNullOrWhiteSpace(_config.Widgets.WeatherLocation))
        {
            try
            {
                string q = Uri.EscapeDataString(_config.Widgets.WeatherLocation.Trim());
                string json = await _http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?name={q}&count=1&language=en&format=json")
                    .ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)
                {
                    var first = results[0];
                    return (
                        first.GetProperty("latitude").GetDouble(),
                        first.GetProperty("longitude").GetDouble(),
                        first.GetProperty("name").GetString() ?? _config.Widgets.WeatherLocation);
                }
            }
            catch
            {
                // Fall back to IP geolocation
            }
        }

        // Automatic IP geolocation (no key required)
        try
        {
            string json = await _http.GetStringAsync("https://get.geojs.io/v1/ip/geo.json").ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (double.TryParse(doc.RootElement.GetProperty("latitude").GetString(), CultureInfo.InvariantCulture, out double lat)
                && double.TryParse(doc.RootElement.GetProperty("longitude").GetString(), CultureInfo.InvariantCulture, out double lon))
            {
                string city = doc.RootElement.TryGetProperty("city", out var c) && !string.IsNullOrWhiteSpace(c.GetString())
                    ? c.GetString()!
                    : "Local Weather";
                return (lat, lon, city);
            }
        }
        catch
        {
            // Network offline or blocked.
        }

        return null;
    }

    private void UpdateAllUi()
    {
        string tempFormatted = FormatTemp(_currentTempC);
        string glyph = GetWeatherGlyph(_currentWeatherCode);

        _dockGlyphText.Text = glyph;
        _dockTempText.Text = tempFormatted;
        GlanceText = _currentTempC.HasValue
            ? $"{_locationName} · {tempFormatted} ({GetWeatherDescription(_currentWeatherCode)})"
            : "Weather";

        Updated?.Invoke(this, EventArgs.Empty);
        UpdatePopupUi();
    }

    private void UpdatePopupUi()
    {
        if (_popupLocationText is null || _popupBigTempText is null || _popupConditionText is null || _popupForecastPanel is null)
        {
            return;
        }

        _popupLocationText.Text = _locationName;
        _popupBigTempText.Text = FormatTemp(_currentTempC);
        string cond = GetWeatherDescription(_currentWeatherCode);
        _popupConditionText.Text = _windKmh.HasValue ? $"{cond} · Wind {_windKmh:F0} km/h" : cond;

        _popupForecastPanel.Children.Clear();
        if (_forecast.Count == 0)
        {
            var loading = new TextBlock { Text = "Fetching 3-day forecast...", FontSize = 12, Opacity = 0.65 };
            loading.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");
            _popupForecastPanel.Children.Add(loading);
            return;
        }

        foreach (var day in _forecast)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dayText = new TextBlock { Text = day.DayLabel, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            dayText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

            var glyphText = new TextBlock { Text = day.Glyph, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center };

            var rangeText = new TextBlock
            {
                Text = $"{FormatTemp(day.MaxC)} / {FormatTemp(day.MinC)}",
                FontSize = 12,
                Opacity = 0.85,
                VerticalAlignment = VerticalAlignment.Center
            };
            rangeText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

            Grid.SetColumn(dayText, 0);
            Grid.SetColumn(glyphText, 1);
            Grid.SetColumn(rangeText, 2);

            row.Children.Add(dayText);
            row.Children.Add(glyphText);
            row.Children.Add(rangeText);
            _popupForecastPanel.Children.Add(row);
        }
    }

    private string FormatTemp(double? tempC)
    {
        if (!tempC.HasValue) return "--°";
        double val = _config.Widgets.UseFahrenheit ? (tempC.Value * 9.0 / 5.0) + 32.0 : tempC.Value;
        return $"{Math.Round(val)}°";
    }

    private static string GetWeatherGlyph(int code) => code switch
    {
        0 => "☀",
        1 or 2 => "⛅",
        3 => "☁",
        45 or 48 => "🌫",
        51 or 53 or 55 or 61 or 63 or 65 or 80 or 81 or 82 => "🌧",
        71 or 73 or 75 or 85 or 86 => "❄",
        95 or 96 or 99 => "⛈",
        _ => "⛅"
    };

    private static string GetWeatherDescription(int code) => code switch
    {
        0 => "Clear Sky",
        1 => "Mainly Clear",
        2 => "Partly Cloudy",
        3 => "Overcast",
        45 or 48 => "Foggy",
        51 or 53 or 55 => "Drizzle",
        61 or 63 or 65 => "Rain",
        71 or 73 or 75 => "Snow",
        80 or 81 or 82 => "Rain Showers",
        95 or 96 or 99 => "Thunderstorm",
        _ => "Loading..."
    };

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
        _refreshTimer.Stop();
        _http.Dispose();
    }
}
