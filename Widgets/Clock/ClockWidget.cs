using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GlassDock.Models;

namespace GlassDock.Widgets.Clock;

/// <summary>
/// Clock & Calendar widget styled with GlassTheme tokens:
/// 300px popup, 34pt light Big Number time, 32px month calendar cells,
/// accent-filled Today circle with white text, and secondary-colored weekends.
/// </summary>
public sealed class ClockWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Colors.Transparent);
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Colors.Transparent);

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
    private bool _isSuspended;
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
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _dockDayText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        _dockTimeText = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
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

        _timer = new DispatcherTimer(DispatcherPriority.Background);
        _timer.Tick += OnTick;
        ScheduleNextTick();
        _timer.Start();
    }

    public UIElement CreateDockVisual() => _dockTile;

    public UIElement CreatePopup()
    {
        _displayedMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        var root = new StackPanel { Width = 268 }; // 268 + 32 padding = 300px total popup width

        // 34pt Light Big Number time
        _popupTimeText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _popupTimeText.SetResourceReference(FrameworkElement.StyleProperty, "GlassBigNumberTextStyle");

        _popupDateText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 14)
        };
        _popupDateText.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");

        root.Children.Add(_popupTimeText);
        root.Children.Add(_popupDateText);

        // Month navigation row with Segoe Fluent Icons
        var navGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var prevBtn = CreateGlyphCircleButton("\uE76B", "Previous month");
        prevBtn.Click += (_, _) =>
        {
            _displayedMonth = _displayedMonth.AddMonths(-1);
            RenderCalendar();
        };

        _popupMonthHeader = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _popupMonthHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var todayBtn = new Button
        {
            Content = "Today",
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 0),
            FontSize = 11.5
        };
        todayBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        todayBtn.Click += (_, _) =>
        {
            _displayedMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            RenderCalendar();
        };

        var nextBtn = CreateGlyphCircleButton("\uE76C", "Next month");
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

        // 7x7 Month calendar grid with 32px cells
        _calendarGrid = new Grid();
        for (int c = 0; c < 7; c++)
        {
            _calendarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        _calendarGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
        for (int r = 0; r < 6; r++)
        {
            _calendarGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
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
        if (!_isSuspended)
        {
            _timer.Interval = TimeSpan.FromSeconds(1);
            if (!_timer.IsEnabled) _timer.Start();
        }
    }

    public void OnPopupClosed()
    {
        _isPopupOpen = false;
        _popupTimeText = null;
        _popupDateText = null;
        _popupMonthHeader = null;
        _calendarGrid = null;
        if (!_isSuspended) ScheduleNextTick();
    }

    public void SetSuspended(bool suspended)
    {
        if (_disposed || _isSuspended == suspended) return;
        _isSuspended = suspended;
        if (suspended)
        {
            _timer.Stop();
        }
        else
        {
            UpdateTimeDisplay(force: true);
            if (_isPopupOpen) UpdatePopupTime();
            ScheduleNextTick();
            _timer.Start();
        }
    }

    private void ScheduleNextTick()
    {
        if (_isPopupOpen)
        {
            _timer.Interval = TimeSpan.FromSeconds(1);
            return;
        }

        // Sleep directly until the next minute boundary when popup is closed (zero 1s idle ticks)
        var now = DateTime.Now;
        int msUntilNextMinute = Math.Max(500, ((60 - now.Second) * 1000) - now.Millisecond + 100);
        _timer.Interval = TimeSpan.FromMilliseconds(msUntilNextMinute);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || _isSuspended) return;

        UpdateTimeDisplay(force: false);
        if (_isPopupOpen) UpdatePopupTime();
        else ScheduleNextTick();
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
        string fmt = _config.Widgets.Use24HourClock ? "HH:mm" : "h:mm";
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
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            hdr.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetRow(hdr, 0);
            Grid.SetColumn(hdr, c);
            _calendarGrid.Children.Add(hdr);
        }

        DateTime today = DateTime.Today;
        int startCol = (int)_displayedMonth.DayOfWeek;
        DateTime gridStart = _displayedMonth.AddDays(-startCol);

        for (int idx = 0; idx < 42; idx++)
        {
            DateTime cellDate = gridStart.AddDays(idx);
            int row = 1 + (idx / 7);
            int col = idx % 7;
            bool isCurrentMonth = cellDate.Month == _displayedMonth.Month && cellDate.Year == _displayedMonth.Year;
            bool isToday = cellDate == today;
            bool isWeekend = cellDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

            var cellBorder = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (isToday)
            {
                cellBorder.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            }

            var label = new TextBlock
            {
                Text = cellDate.Day.ToString(CultureInfo.InvariantCulture),
                FontSize = 12.5,
                FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (isToday)
            {
                label.Foreground = Brushes.White;
            }
            else if (!isCurrentMonth)
            {
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");
            }
            else if (isWeekend)
            {
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            }
            else
            {
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            }

            cellBorder.Child = label;
            Grid.SetRow(cellBorder, row);
            Grid.SetColumn(cellBorder, col);
            _calendarGrid.Children.Add(cellBorder);
        }
    }

    private static Button CreateGlyphCircleButton(string glyph, string name)
    {
        var btn = new Button
        {
            Width = 28,
            Height = 28,
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                FontSize = 12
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
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
