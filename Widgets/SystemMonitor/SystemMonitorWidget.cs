using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassDock.Core;

namespace GlassDock.Widgets.SystemMonitor;

/// <summary>
/// Liquid-glass System Monitor widget (320px popup):
/// - 3 lightweight custom sparkline controls (CPU, RAM, Network) with gradient fill under the line
/// - Polls every 2 seconds ONLY while the popup is open (0% idle CPU when closed)
/// </summary>
public sealed class SystemMonitorWidget : IWidget
{
    private const int HistoryPoints = 24;
    private const double GraphWidth = 262.0;
    private const double GraphHeight = 38.0;

    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xCC, 0x16, 0x22, 0x30));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly Color CpuColor = Color.FromRgb(0x0A, 0x84, 0xFF);
    private static readonly Color RamColor = Color.FromRgb(0xBF, 0x5A, 0xF2);
    private static readonly Color NetColor = Color.FromRgb(0x30, 0xD1, 0x58);

    private readonly DispatcherTimer _pollTimer;
    private readonly Border _dockTile;

    private readonly Queue<double> _cpuHistory = new(HistoryPoints);
    private readonly Queue<double> _ramHistory = new(HistoryPoints);
    private readonly Queue<double> _netHistory = new(HistoryPoints);

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private long _prevNetBytes;
    private DateTime _prevSampleUtc;
    private bool _hasBaseline;

    private TextBlock? _cpuValueText;
    private TextBlock? _ramValueText;
    private TextBlock? _netValueText;
    private Polyline? _cpuLine;
    private Polygon? _cpuArea;
    private Polyline? _ramLine;
    private Polygon? _ramArea;
    private Polyline? _netLine;
    private Polygon? _netArea;
    private bool _disposed;

    public string Id => "sysmon";
    public string Title => "System Monitor";
    public ImageSource? Icon => null;
    public string GlanceText => "System Monitor";

    public event EventHandler? Updated;

    public SystemMonitorWidget()
    {
        var glyph = new TextBlock
        {
            Text = "\uE9D9", // Segoe Fluent Diagnostic / Pulse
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

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _pollTimer.Tick += (_, _) => SampleAndRender();
    }

    public UIElement CreateDockVisual() => _dockTile;

    public UIElement CreatePopup()
    {
        var root = new StackPanel { Width = 288 }; // 320px popup

        var (cpuCard, cpuText, cpuLine, cpuArea) = CreateMetricCard("CPU", CpuColor);
        _cpuValueText = cpuText;
        _cpuLine = cpuLine;
        _cpuArea = cpuArea;

        var (ramCard, ramText, ramLine, ramArea) = CreateMetricCard("Memory", RamColor);
        ramCard.Margin = new Thickness(0, 10, 0, 0);
        _ramValueText = ramText;
        _ramLine = ramLine;
        _ramArea = ramArea;

        var (netCard, netText, netLine, netArea) = CreateMetricCard("Network", NetColor);
        netCard.Margin = new Thickness(0, 10, 0, 0);
        _netValueText = netText;
        _netLine = netLine;
        _netArea = netArea;

        root.Children.Add(cpuCard);
        root.Children.Add(ramCard);
        root.Children.Add(netCard);

        return root;
    }

    public void OnPopupOpened()
    {
        _hasBaseline = false;
        SampleAndRender();
        _pollTimer.Start();
    }

    public void OnPopupClosed()
    {
        _pollTimer.Stop();
        _cpuValueText = null;
        _ramValueText = null;
        _netValueText = null;
        _cpuLine = null;
        _cpuArea = null;
        _ramLine = null;
        _ramArea = null;
        _netLine = null;
        _netArea = null;
    }

    private void SampleAndRender()
    {
        if (_disposed) return;

        try
        {
            double cpuPct = ReadCpuPercent();
            var (ramPct, usedGb, totalGb) = ReadMemoryStats();
            double netKBps = ReadNetworkKBps();

            PushSample(_cpuHistory, cpuPct);
            PushSample(_ramHistory, ramPct);
            PushSample(_netHistory, netKBps);

            if (_cpuValueText is not null) _cpuValueText.Text = $"{cpuPct:F0}%";
            if (_ramValueText is not null) _ramValueText.Text = $"{ramPct:F0}% ({usedGb:F1}/{totalGb:F0} GB)";
            if (_netValueText is not null)
            {
                _netValueText.Text = netKBps >= 1024
                    ? $"{netKBps / 1024.0:F2} MB/s"
                    : $"{netKBps:F0} KB/s";
            }

            RenderSparkline(_cpuLine, _cpuArea, _cpuHistory, 100.0);
            RenderSparkline(_ramLine, _ramArea, _ramHistory, 100.0);
            double maxNet = Math.Max(256.0, _netHistory.Count > 0 ? _netHistory.Max() * 1.15 : 256.0);
            RenderSparkline(_netLine, _netArea, _netHistory, maxNet);
        }
        catch (Exception ex)
        {
            Logger.Warn($"System monitor sampling failed: {ex.Message}");
        }
    }

    private double ReadCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt)) return 0;

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasBaseline)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _prevNetBytes = ReadTotalNetworkBytes();
            _prevSampleUtc = DateTime.UtcNow;
            _hasBaseline = true;
            return 0;
        }

        ulong idleDelta = idle - _prevIdle;
        ulong totalDelta = (kernel - _prevKernel) + (user - _prevUser);

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        return totalDelta == 0 ? 0 : Math.Clamp((1.0 - ((double)idleDelta / totalDelta)) * 100.0, 0.0, 100.0);
    }

    private static (double Percent, double UsedGb, double TotalGb) ReadMemoryStats()
    {
        var status = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0) return (0, 0, 0);

        double totalGb = status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        double usedGb = (status.ullTotalPhys - status.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
        return (status.dwMemoryLoad, usedGb, totalGb);
    }

    private double ReadNetworkKBps()
    {
        long total = ReadTotalNetworkBytes();
        var now = DateTime.UtcNow;
        double secs = (now - _prevSampleUtc).TotalSeconds;
        _prevSampleUtc = now;

        long delta = Math.Max(0, total - _prevNetBytes);
        _prevNetBytes = total;
        return secs > 0.1 ? (delta / 1024.0) / secs : 0.0;
    }

    private static long ReadTotalNetworkBytes()
    {
        long sum = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            try
            {
                var stats = nic.GetIPStatistics();
                sum += stats.BytesReceived + stats.BytesSent;
            }
            catch
            {
                // Ignore.
            }
        }
        return sum;
    }

    private static void PushSample(Queue<double> q, double val)
    {
        if (q.Count >= HistoryPoints) q.Dequeue();
        q.Enqueue(val);
    }

    private static void RenderSparkline(Polyline? line, Polygon? area, Queue<double> values, double maxVal)
    {
        if (line is null || area is null || values.Count == 0) return;

        double[] arr = [.. values];
        double step = GraphWidth / (HistoryPoints - 1);
        double startX = GraphWidth - ((arr.Length - 1) * step);

        var linePts = new PointCollection(arr.Length);
        var areaPts = new PointCollection(arr.Length + 2);

        areaPts.Add(new Point(startX, GraphHeight));
        for (int i = 0; i < arr.Length; i++)
        {
            double x = startX + (i * step);
            double norm = Math.Clamp(arr[i] / Math.Max(1.0, maxVal), 0.0, 1.0);
            double y = GraphHeight - (norm * (GraphHeight - 4.0)) - 2.0;
            var pt = new Point(x, y);
            linePts.Add(pt);
            areaPts.Add(pt);
        }
        areaPts.Add(new Point(startX + ((arr.Length - 1) * step), GraphHeight));

        line.Points = linePts;
        area.Points = areaPts;
    }

    private static (Border Card, TextBlock ValueText, Polyline Line, Polygon Area) CreateMetricCard(string label, Color color)
    {
        var stroke = FreezeBrush(color);
        var fillGrad = new LinearGradientBrush(
            Color.FromArgb(0x55, color.R, color.G, color.B),
            Color.FromArgb(0x00, color.R, color.G, color.B),
            new Point(0, 0),
            new Point(0, 1));
        fillGrad.Freeze();

        var stack = new StackPanel();
        var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock { Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var value = new TextBlock { Text = "--", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = stroke };

        Grid.SetColumn(title, 0);
        Grid.SetColumn(value, 1);
        header.Children.Add(title);
        header.Children.Add(value);

        var area = new Polygon { Fill = fillGrad };
        var line = new Polyline
        {
            Stroke = stroke,
            StrokeThickness = 2.0,
            StrokeLineJoin = PenLineJoin.Round
        };

        var canvas = new Canvas
        {
            Width = GraphWidth,
            Height = GraphHeight,
            ClipToBounds = true
        };
        canvas.Children.Add(area);
        canvas.Children.Add(line);

        stack.Children.Add(header);
        stack.Children.Add(canvas);

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack
        };
        card.SetResourceReference(Border.BackgroundProperty, "GlassSubtleFillBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "IconPlateBorderBrush");

        return (card, value, line, area);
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
        _pollTimer.Stop();
        _ = Updated;
    }
}
