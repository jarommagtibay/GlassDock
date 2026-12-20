using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Widgets.Pomodoro;

/// <summary>
/// Pomodoro Timer widget (25/5 default) with a live circular progress ring on the dock icon
/// and a floating glass completion notification + chime when a session finishes.
/// Timer runs ONLY while actively counting down (0% idle CPU when paused/stopped).
/// </summary>
public sealed class PomodoroWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xD8, 0x2C, 0x1D, 0x22));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush WorkRingBrush = FreezeBrush(Color.FromRgb(0xF4, 0x3F, 0x5E));
    private static readonly SolidColorBrush BreakRingBrush = FreezeBrush(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush TrackRingBrush = FreezeBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ControlBgBrush = FreezeBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80));

    private readonly DockConfig _config;
    private readonly DispatcherTimer _timer;
    private readonly Border _dockTile;
    private readonly System.Windows.Shapes.Path _progressArcPath;
    private readonly TextBlock _dockTimerText;

    private bool _isBreakPhase;
    private bool _isRunning;
    private int _totalSeconds;
    private int _remainingSeconds;
    private bool _disposed;

    // Popup controls
    private TextBlock? _popupPhaseText;
    private TextBlock? _popupCountdownText;
    private Button? _popupStartPauseBtn;

    public string Id => "pomodoro";
    public string Title => "Pomodoro Timer";
    public ImageSource? Icon => null;
    public string GlanceText { get; private set; } = "Pomodoro · 25:00";

    public event EventHandler? Updated;

    public PomodoroWidget(DockConfig config)
    {
        _config = config;
        _totalSeconds = Math.Clamp(_config.Widgets.PomodoroWorkMinutes, 1, 120) * 60;
        _remainingSeconds = _totalSeconds;

        var trackRing = new Ellipse
        {
            Width = 38,
            Height = 38,
            Stroke = TrackRingBrush,
            StrokeThickness = 3.0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _progressArcPath = new System.Windows.Shapes.Path
        {
            Stroke = WorkRingBrush,
            StrokeThickness = 3.0,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 46,
            Height = 46
        };

        _dockTimerText = new TextBlock
        {
            Text = "25m",
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var grid = new Grid();
        grid.Children.Add(trackRing);
        grid.Children.Add(_progressArcPath);
        grid.Children.Add(_dockTimerText);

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

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += OnTick;

        UpdateVisuals();
    }

    public UIElement CreateDockVisual() => _dockTile;

    public UIElement CreatePopup()
    {
        var root = new StackPanel { Width = 260 };

        _popupPhaseText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = _isBreakPhase ? BreakRingBrush : WorkRingBrush
        };

        _popupCountdownText = new TextBlock
        {
            FontSize = 40,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 14)
        };
        _popupCountdownText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        _popupStartPauseBtn = CreateButton(_isRunning ? "Pause" : "Start", _isBreakPhase ? BreakRingBrush : WorkRingBrush, Brushes.White);
        _popupStartPauseBtn.MinWidth = 82;
        _popupStartPauseBtn.Click += (_, _) => ToggleStartPause();

        var resetBtn = CreateButton("Reset", ControlBgBrush, null);
        resetBtn.Margin = new Thickness(8, 0, 8, 0);
        resetBtn.Click += (_, _) => ResetPhase();

        var skipBtn = CreateButton("Skip", ControlBgBrush, null);
        skipBtn.Click += (_, _) => SwitchPhase(notify: false);

        btnRow.Children.Add(_popupStartPauseBtn);
        btnRow.Children.Add(resetBtn);
        btnRow.Children.Add(skipBtn);

        root.Children.Add(_popupPhaseText);
        root.Children.Add(_popupCountdownText);
        root.Children.Add(btnRow);

        UpdatePopupUi();
        return root;
    }

    public void OnPopupClosed()
    {
        _popupPhaseText = null;
        _popupCountdownText = null;
        _popupStartPauseBtn = null;
    }

    private void ToggleStartPause()
    {
        _isRunning = !_isRunning;
        if (_isRunning)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }

        UpdateVisuals();
    }

    private void ResetPhase()
    {
        _isRunning = false;
        _timer.Stop();
        _totalSeconds = (_isBreakPhase
            ? Math.Clamp(_config.Widgets.PomodoroBreakMinutes, 1, 60)
            : Math.Clamp(_config.Widgets.PomodoroWorkMinutes, 1, 120)) * 60;
        _remainingSeconds = _totalSeconds;
        UpdateVisuals();
    }

    private void SwitchPhase(bool notify)
    {
        _isRunning = false;
        _timer.Stop();

        string completedPhase = _isBreakPhase ? "Break finished — time to focus!" : "Focus session complete — take a break!";
        _isBreakPhase = !_isBreakPhase;
        _totalSeconds = (_isBreakPhase
            ? Math.Clamp(_config.Widgets.PomodoroBreakMinutes, 1, 60)
            : Math.Clamp(_config.Widgets.PomodoroWorkMinutes, 1, 120)) * 60;
        _remainingSeconds = _totalSeconds;

        UpdateVisuals();

        if (notify)
        {
            ShowCompletionNotification(completedPhase);
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || !_isRunning) return;

        _remainingSeconds--;
        if (_remainingSeconds <= 0)
        {
            SwitchPhase(notify: true);
            return;
        }

        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        double progress = _totalSeconds > 0
            ? Math.Clamp(1.0 - ((double)_remainingSeconds / _totalSeconds), 0.0, 1.0)
            : 0.0;

        _progressArcPath.Stroke = _isBreakPhase ? BreakRingBrush : WorkRingBrush;
        _progressArcPath.Data = BuildArcGeometry(23, 23, 19, progress);

        int mins = _remainingSeconds / 60;
        int secs = _remainingSeconds % 60;
        _dockTimerText.Text = mins >= 1 ? $"{mins}m" : $"{secs}s";

        string phase = _isBreakPhase ? "Break" : "Focus";
        GlanceText = $"Pomodoro ({phase}) · {mins:D2}:{secs:D2}";
        Updated?.Invoke(this, EventArgs.Empty);

        UpdatePopupUi();
    }

    private void UpdatePopupUi()
    {
        if (_popupPhaseText is null || _popupCountdownText is null || _popupStartPauseBtn is null) return;

        int mins = _remainingSeconds / 60;
        int secs = _remainingSeconds % 60;
        _popupPhaseText.Text = _isBreakPhase ? "BREAK TIME" : "FOCUS SESSION";
        _popupPhaseText.Foreground = _isBreakPhase ? BreakRingBrush : WorkRingBrush;
        _popupCountdownText.Text = $"{mins:D2}:{secs:D2}";
        _popupStartPauseBtn.Content = _isRunning ? "Pause" : "Start";
        _popupStartPauseBtn.Background = _isBreakPhase ? BreakRingBrush : WorkRingBrush;
    }

    private static Geometry BuildArcGeometry(double cx, double cy, double radius, double fraction)
    {
        if (fraction <= 0.001) return Geometry.Empty;

        if (fraction >= 0.999)
        {
            var full = new EllipseGeometry(new Point(cx, cy), radius, radius);
            full.Freeze();
            return full;
        }

        double angleRad = (fraction * 360.0 - 90.0) * (Math.PI / 180.0);
        var start = new Point(cx, cy - radius);
        var end = new Point(cx + radius * Math.Cos(angleRad), cy + radius * Math.Sin(angleRad));

        var seg = new ArcSegment(end, new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true);
        var fig = new PathFigure(start, [seg], false);
        var geo = new PathGeometry([fig]);
        geo.Freeze();
        return geo;
    }

    private static void ShowCompletionNotification(string message)
    {
        try
        {
            SystemSounds.Asterisk.Play();

            var toast = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                Content = new Border
                {
                    CornerRadius = new CornerRadius(14),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(16, 10, 16, 10),
                    Margin = new Thickness(12),
                    Background = FreezeBrush(Color.FromArgb(0xEC, 0x1E, 0x20, 0x28)),
                    BorderBrush = FreezeBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)),
                    Child = new TextBlock
                    {
                        Text = $"🍅  {message}",
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Brushes.White
                    }
                }
            };

            toast.Loaded += (_, _) =>
            {
                var work = SystemParameters.WorkArea;
                toast.Left = work.Right - toast.ActualWidth - 16;
                toast.Top = work.Bottom - toast.ActualHeight - 100;
            };

            toast.MouseLeftButtonUp += (_, _) => toast.Close();
            toast.Show();

            var closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            closeTimer.Tick += (_, _) =>
            {
                closeTimer.Stop();
                if (toast.IsLoaded) toast.Close();
            };
            closeTimer.Start();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed showing Pomodoro toast notification: {ex.Message}");
        }
    }

    private static Button CreateButton(string text, Brush bg, Brush? fg)
    {
        var btn = new Button
        {
            Content = text,
            Padding = new Thickness(14, 7, 14, 7),
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Background = bg,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        if (fg is not null)
        {
            btn.Foreground = fg;
        }
        else
        {
            btn.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
        }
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
