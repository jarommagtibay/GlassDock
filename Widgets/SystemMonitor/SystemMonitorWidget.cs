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
/// System Monitor widget showing CPU %, RAM %, and Network speed as live sparkline graphs.
/// Uses lightweight Win32 GetSystemTimes + GlobalMemoryStatusEx + NetworkInterface.
/// STRICT OPTIMIZATION: polls every 2 seconds ONLY while the popup is open (0% idle CPU when closed).
/// </summary>
public sealed class SystemMonitorWidget : IWidget
{
    private const int HistoryPoints = 24;

    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xD8, 0x18, 0x26, 0x33));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardBgBrush = FreezeBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80));
    private static readonly SolidColorBrush CpuBrush = FreezeBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush RamBrush = FreezeBrush(Color.FromRgb(0xA8, 0x55, 0xF7));
    private static readonly SolidColorBrush NetBrush = FreezeBrush(Color.FromRgb(0x34, 0xD3, 0x99));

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
    private Polyline? _ramLine;
    private Polyline? _netLine;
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
            Text = "📊",
            FontSize = 21,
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
        var root = new StackPanel { Width = 296 };

        var (cpuCard, cpuText, cpuLine) = CreateMetricCard("CPU Usage", CpuBrush);
        _cpuValueText = cpuText;
        _cpuLine = cpuLine;

        var (ramCard, ramText, ramLine) = CreateMetricCard("Memory", RamBrush);
        ramCard.Margin = new Thickness(0, 8, 0, 0);
        _ramValueText = ramText;
        _ramLine = ramLine;

        var (netCard, netText, netLine) = CreateMetricCard("Network", NetBrush);
        netCard.Margin = new Thickness(0, 8, 0, 0);
        _netValueText = netText;
        _netLine = netLine;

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
        // Strictly pause all polling when popup closes -> 0% idle CPU
        _pollTimer.Stop();
        _cpuValueText = null;
        _ramValueText = null;
        _netValueText = null;
        _cpuLine = null;
        _ramLine = null;
        _netLine = null;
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

            RenderSparkline(_cpuLine, _cpuHistory, 100.0);
            RenderSparkline(_ramLine, _ramHistory, 100.0);
            double maxNet = Math.Max(256.0, _netHistory.Count > 0 ? _netHistory.Max() * 1.15 : 256.0);
            RenderSparkline(_netLine, _netHistory, maxNet);
        }
        catch (Exception ex)
        {
            Logger.Warn($"System monitor sampling failed: {ex.Message}");
        }
    }

    private double ReadCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return 0;
        }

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

        if (totalDelta == 0) return 0;
        return Math.Clamp((1.0 - ((double)idleDelta / totalDelta)) * 100.0, 0.0, 100.0);
    }

    private static (double Percent, double UsedGb, double TotalGb) ReadMemoryStats()
    {
        var status = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };

        if (!NativeMethods.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return (0, 0, 0);
        }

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
            if (nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            try
            {
                var stats = nic.GetIPStatistics();
                sum += stats.BytesReceived + stats.BytesSent;
            }
            catch
            {
                // Ignore transient NIC errors.
            }
        }
        return sum;
    }

    private static void PushSample(Queue<double> q, double val)
    {
        if (q.Count >= HistoryPoints) q.Dequeue();
        q.Enqueue(val);
    }

    private static void RenderSparkline(Polyline? line, Queue<double> values, double maxVal)
    {
        if (line is null || values.Count == 0) return;

        const double width = 266.0;
        const double height = 34.0;

        var pts = new PointCollection(values.Count);
        double[] arr = [.. values];
        double step = arr.Length > 1 ? width / (HistoryPoints - 1) : width;
        double startX = width - ((arr.Length - 1) * step);

        for (int i = 0; i < arr.Length; i++)
        {
            double x = startX + (i * step);
            double norm = Math.Clamp(arr[i] / Math.Max(1.0, maxVal), 0.0, 1.0);
            double y = height - (norm * (height - 4.0)) - 2.0;
            pts.Add(new Point(x, y));
        }

        line.Points = pts;
    }

    private static (Border Card, TextBlock ValueText, Polyline Line) CreateMetricCard(string label, Brush stroke)
    {
        var stack = new StackPanel();
        var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        var value = new TextBlock { Text = "--", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = stroke };

        Grid.SetColumn(title, 0);
        Grid.SetColumn(value, 1);
        header.Children.Add(title);
        header.Children.Add(value);

        var line = new Polyline
        {
            Stroke = stroke,
            StrokeThickness = 2.0,
            StrokeLineJoin = PenLineJoin.Round
        };

        var canvas = new Canvas
        {
            Width = 266,
            Height = 34,
            ClipToBounds = true
        };
        canvas.Children.Add(line);

        stack.Children.Add(header);
        stack.Children.Add(canvas);

        var card = new Border
        {
            Background = CardBgBrush,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            Child = stack
        };

        return (card, value, line);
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
