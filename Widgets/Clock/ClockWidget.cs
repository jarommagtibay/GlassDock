using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GlassDock.Models;

namespace GlassDock.Widgets.Clock;

/// <summary>
/// Clock & Calendar widget.
/// Dock tile shows crisp live time + weekday (1s timer); popup shows live clock + month calendar with today highlighted.
/// </summary>
public sealed class ClockWidget : IWidget
{
    private static readonly SolidColorBrush AccentBrush = FreezeBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xD8, 0x1F, 0x24, 0x30));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SubtleTextBrush = FreezeBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DayHoverBrush = FreezeBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80));

    private readonly DockConfig _config;
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _dockDayText;
    private readonly TextBlock _dockTimeText;
    private readonly Border _dockTile;

    private TextBlock? _popupTimeText;
    private TextBlock? _popupDateText;
    private TextBlock? _popupMonthHeader;
    private Grid? _calendarGrid;
    private DateTime _displayedMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private bool _isPopupOpen;
    private string _lastMinuteKey = string.Empty;
    private bool _disposed;

    public string Id => "clock";
    public string Title => "Clock & Calendar";
    public ImageSource? Icon => null;
    public string GlanceText { get; private set; } = string.Empty;

    public event EventHandler? Updated;

    public ClockWidget(DockConfig config)
    {
        _config = config;

        _dockDayText = new TextBlock
        {
            FontSize = 9,
            FontWeight = FontWeights.SemiBold,
            Foreground = AccentBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 5, 0, 0)
        };

        _dockTimeText = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 0)
        };

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(_dockDayText);
        stack.Children.Add(_dockTimeText);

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

        UpdateTimeDisplay(force: true);

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public UIElement CreateDockVisual() => _dockTile;

    public UIElement CreatePopup()
    {
        _displayedMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        var root = new StackPanel { Width = 286 };

        // Live digital clock header
        _popupTimeText = new TextBlock
        {
            FontSize = 30,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _popupTimeText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        _popupDateText = new TextBlock
        {
            FontSize = 12.5,
            Opacity = 0.72,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 14)
        };
        _popupDateText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        root.Children.Add(_popupTimeText);
        root.Children.Add(_popupDateText);

        // Month navigation row
        var navGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var prevBtn = CreateNavButton("‹");
        prevBtn.Click += (_, _) =>
        {
            _displayedMonth = _displayedMonth.AddMonths(-1);
            RenderCalendar();
        };

        _popupMonthHeader = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _popupMonthHeader.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        var todayBtn = CreateNavButton("Today");
        todayBtn.Margin = new Thickness(0, 0, 4, 0);
        todayBtn.Click += (_, _) =>
        {
            _displayedMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            RenderCalendar();
        };

        var nextBtn = CreateNavButton("›");
        nextBtn.Click += (_, _) =>
        {
            _displayedMonth = _displayedMonth.AddMonths(1);
            RenderCalendar();
        };

        Grid.SetColumn(prevBtn, 0);
        Grid.SetColumn(_popupMonthHeader, 1);
        Grid.SetColumn(todayBtn, 2);
        Grid.SetColumn(nextBtn, 3);

        navGrid.Children.Add(prevBtn);
        navGrid.Children.Add(_popupMonthHeader);
        navGrid.Children.Add(todayBtn);
        navGrid.Children.Add(nextBtn);
        root.Children.Add(navGrid);

        // Weekday headers + 6-row calendar grid
        _calendarGrid = new Grid();
        for (int c = 0; c < 7; c++)
        {
            _calendarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (int r = 0; r < 7; r++)
        {
            _calendarGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        }

        root.Children.Add(_calendarGrid);

        UpdatePopupTime();
        RenderCalendar();

        return root;
    }

    public void OnPopupOpened()
    {
        _isPopupOpen = true;
        UpdatePopupTime();
    }

    public void OnPopupClosed()
    {
        _isPopupOpen = false;
        _popupTimeText = null;
        _popupDateText = null;
        _popupMonthHeader = null;
        _calendarGrid = null;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed) return;

        UpdateTimeDisplay(force: false);

        if (_isPopupOpen)
        {
            UpdatePopupTime();
        }
    }

    private void UpdateTimeDisplay(bool force)
    {
        var now = DateTime.Now;
        string minuteKey = $"{now:yyyyMMddHHmm}|{_config.Widgets.Use24HourClock}";
        if (!force && minuteKey == _lastMinuteKey) return;

        _lastMinuteKey = minuteKey;
        string timeFormat = _config.Widgets.Use24HourClock ? "HH:mm" : "h:mm";
        string timeText = now.ToString(timeFormat, CultureInfo.CurrentCulture);
        string dayText = now.ToString("ddd", CultureInfo.CurrentCulture).ToUpperInvariant();

        _dockDayText.Text = dayText;
        _dockTimeText.Text = timeText;
        GlanceText = $"{now:ddd, MMM d} · {timeText}";
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void UpdatePopupTime()
    {
        if (_popupTimeText is null || _popupDateText is null) return;

        var now = DateTime.Now;
        string fmt = _config.Widgets.Use24HourClock ? "HH:mm:ss" : "h:mm:ss tt";
        _popupTimeText.Text = now.ToString(fmt, CultureInfo.CurrentCulture);
        _popupDateText.Text = now.ToString("dddd, MMMM d, yyyy", CultureInfo.CurrentCulture);
    }

    private void RenderCalendar()
    {
        if (_calendarGrid is null || _popupMonthHeader is null) return;

        _calendarGrid.Children.Clear();
        _popupMonthHeader.Text = _displayedMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture);

        string[] dayHeaders = ["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"];
        for (int c = 0; c < 7; c++)
        {
            var hdr = new TextBlock
            {
                Text = dayHeaders[c],
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            hdr.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");
            Grid.SetRow(hdr, 0);
            Grid.SetColumn(hdr, c);
            _calendarGrid.Children.Add(hdr);
        }

        DateTime today = DateTime.Today;
        int startCol = (int)_displayedMonth.DayOfWeek;
        int daysInMonth = DateTime.DaysInMonth(_displayedMonth.Year, _displayedMonth.Month);
        DateTime gridStart = _displayedMonth.AddDays(-startCol);

        for (int idx = 0; idx < 42; idx++)
        {
            DateTime cellDate = gridStart.AddDays(idx);
            int row = 1 + (idx / 7);
            int col = idx % 7;
            bool isCurrentMonth = cellDate.Month == _displayedMonth.Month && cellDate.Year == _displayedMonth.Year;
            bool isToday = cellDate == today;

            var cellBorder = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = isToday ? AccentBrush : Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var label = new TextBlock
            {
                Text = cellDate.Day.ToString(CultureInfo.InvariantCulture),
                FontSize = 12,
                FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                Opacity = isToday ? 1.0 : (isCurrentMonth ? 0.92 : 0.32),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (isToday)
            {
                label.Foreground = Brushes.White;
            }
            else
            {
                label.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");
            }

            cellBorder.Child = label;
            Grid.SetRow(cellBorder, row);
            Grid.SetColumn(cellBorder, col);
            _calendarGrid.Children.Add(cellBorder);
        }

        _ = daysInMonth;
    }

    private static Button CreateNavButton(string text)
    {
        var btn = new Button
        {
            Content = text,
            MinWidth = 26,
            Height = 24,
            Padding = new Thickness(7, 0, 7, 0),
            Background = DayHoverBrush,
            BorderThickness = new Thickness(0),
            FontSize = 11.5,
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
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
