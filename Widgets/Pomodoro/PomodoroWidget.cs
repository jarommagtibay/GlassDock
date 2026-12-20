using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;
using GlassDock.Views.Controls;

namespace GlassDock.Widgets.Pomodoro;

/// <summary>
/// Liquid-glass Pomodoro Timer widget (25/5 default):
/// - 56px progress ring (accent on white 15% track) on the dock tile + large 152px ring in popup
/// - Glass completion toast notification + chime when a phase ends
/// - Timer runs ONLY while actively counting down (0% idle CPU when paused)
/// </summary>
public sealed class PomodoroWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xCC, 0x22, 0x1A, 0x22));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush TrackRingBrush = FreezeBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)); // White 15%
    private static readonly SolidColorBrush BreakBrush = FreezeBrush(Color.FromRgb(0x30, 0xD1, 0x58));

    private readonly DockConfig _config;
    private readonly DispatcherTimer _timer;
    private readonly Border _dockTile;
    private readonly System.Windows.Shapes.Path _dockArcPath;
    private readonly TextBlock _dockTimerText;

    private bool _isBreakPhase;
    private bool _isRunning;
    private int _totalSeconds;
    private int _remainingSeconds;
    private bool _disposed;

    private TextBlock? _popupPhaseText;
    private TextBlock? _popupCountdownText;
    private System.Windows.Shapes.Path? _popupArcPath;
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

        // 56px internal coordinate space scaled cleanly by DockWindow's Viewbox
        var trackRing = new Ellipse
        {
            Width = 44,
            Height = 44,
            Stroke = TrackRingBrush,
            StrokeThickness = 3.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _dockArcPath = new System.Windows.Shapes.Path
        {
            StrokeThickness = 3.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 56,
            Height = 56
        };
        _dockArcPath.SetResourceReference(Shape.StrokeProperty, "AccentBrush");

        _dockTimerText = new TextBlock
        {
            Text = "25m",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var grid = new Grid { Width = 56, Height = 56 };
        grid.Children.Add(trackRing);
        grid.Children.Add(_dockArcPath);
        grid.Children.Add(_dockTimerText);

        _dockTile = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(14),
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
        var root = new StackPanel { Width = 288 }; // 320px popup

        // Large 152px progress ring centered with Big Number countdown inside
        var ringHost = new Grid
        {
            Width = 152,
            Height = 152,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 16)
        };

        var bgRing = new Ellipse
        {
            Width = 140,
            Height = 140,
            Stroke = TrackRingBrush,
            StrokeThickness = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _popupArcPath = new System.Windows.Shapes.Path
        {
            Width = 152,
            Height = 152,
            StrokeThickness = 6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };

        var centerStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        _popupCountdownText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        _popupCountdownText.SetResourceReference(FrameworkElement.StyleProperty, "GlassBigNumberTextStyle");

        _popupPhaseText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        };

        centerStack.Children.Add(_popupCountdownText);
        centerStack.Children.Add(_popupPhaseText);

        ringHost.Children.Add(bgRing);
        ringHost.Children.Add(_popupArcPath);
        ringHost.Children.Add(centerStack);
        root.Children.Add(ringHost);

        // Glass primary/secondary control buttons
        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        _popupStartPauseBtn = new Button { Content = _isRunning ? "Pause" : "Start", MinWidth = 92 };
        _popupStartPauseBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassPrimaryButtonStyle");
        _popupStartPauseBtn.Click += (_, _) => ToggleStartPause();

        var resetBtn = new Button { Content = "Reset", Margin = new Thickness(8, 0, 8, 0) };
        resetBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        resetBtn.Click += (_, _) => ResetPhase();

        var skipBtn = new Button { Content = "Skip" };
        skipBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
        skipBtn.Click += (_, _) => SwitchPhase(notify: false);

        btnRow.Children.Add(_popupStartPauseBtn);
        btnRow.Children.Add(resetBtn);
        btnRow.Children.Add(skipBtn);
        root.Children.Add(btnRow);

        UpdatePopupUi();
        return root;
    }

    public void OnPopupClosed()
    {
        _popupPhaseText = null;
        _popupCountdownText = null;
        _popupArcPath = null;
        _popupStartPauseBtn = null;
    }

    private void ToggleStartPause()
    {
        _isRunning = !_isRunning;
        if (_isRunning) _timer.Start(); else _timer.Stop();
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

        string completedMsg = _isBreakPhase ? "Break finished — time to focus!" : "Focus session complete — take a break!";
        _isBreakPhase = !_isBreakPhase;
        _totalSeconds = (_isBreakPhase
            ? Math.Clamp(_config.Widgets.PomodoroBreakMinutes, 1, 60)
            : Math.Clamp(_config.Widgets.PomodoroWorkMinutes, 1, 120)) * 60;
        _remainingSeconds = _totalSeconds;

        UpdateVisuals();
        if (notify) ShowCompletionNotification(completedMsg);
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

        if (_isBreakPhase) _dockArcPath.Stroke = BreakBrush;
        else _dockArcPath.SetResourceReference(Shape.StrokeProperty, "AccentBrush");

        _dockArcPath.Data = BuildArcGeometry(28, 28, 22, progress);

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
        if (_popupPhaseText is null || _popupCountdownText is null || _popupStartPauseBtn is null || _popupArcPath is null) return;

        double progress = _totalSeconds > 0
            ? Math.Clamp(1.0 - ((double)_remainingSeconds / _totalSeconds), 0.0, 1.0)
            : 0.0;

        if (_isBreakPhase)
        {
            _popupArcPath.Stroke = BreakBrush;
            _popupPhaseText.Foreground = BreakBrush;
        }
        else
        {
            _popupArcPath.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
            _popupPhaseText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        }

        _popupArcPath.Data = BuildArcGeometry(76, 76, 70, progress);

        int mins = _remainingSeconds / 60;
        int secs = _remainingSeconds % 60;
        _popupPhaseText.Text = _isBreakPhase ? "BREAK" : "FOCUS";
        _popupCountdownText.Text = $"{mins:D2}:{secs:D2}";
        _popupStartPauseBtn.Content = _isRunning ? "Pause" : "Start";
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

            var label = new TextBlock { Text = message, FontSize = 13, FontWeight = FontWeights.SemiBold };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var toast = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                Content = new Grid
                {
                    Margin = new Thickness(24),
                    Children =
                    {
                        new GlassPanel
                        {
                            CornerRadius = new CornerRadius(16),
                            Padding = new Thickness(16, 12, 16, 12),
                            Content = label
                        }
                    }
                }
            };

            toast.Loaded += (_, _) =>
            {
                var work = SystemParameters.WorkArea;
                toast.Left = work.Right - toast.ActualWidth - 8;
                toast.Top = work.Bottom - toast.ActualHeight - 88;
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
