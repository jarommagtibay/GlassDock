using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GlassDock.Core;

/// <summary>
/// Padded-capture frame metadata passed to LiquidGlassShaderEffect so edge refraction
/// samples real desktop pixels up to 40 px outside the glass pill.
/// </summary>
public readonly record struct LiquidBackdropFrame(
    BitmapSource Bitmap,
    Color AverageColor,
    Point PillUvOffset,
    Size PillUvScale,
    Size TextureDipSize);

/// <summary>
/// Captures the desktop region directly behind a GlassPanel at NATIVE resolution
/// with a +40 DIP padded margin on every side (clamped to the monitor):
/// - Direct 1:1 BitBlt (SRCCOPY) with zero downscale and zero CPU blur.
/// - Zero managed pixel array allocation: reads 48 probe pixels straight from DIB memory
///   and uploads via WriteableBitmap.WritePixels(IntPtr) ONLY when pixels actually change.
/// - Cadence: 60 fps (~16 ms) while the cursor is over the dock or backdrop pixels are changing,
///   10 fps (100 ms) lightweight probe check when static, and stops completely when hidden/auto-hidden.
/// - Excludes owner window via WDA_EXCLUDEFROMCAPTURE so the glass never captures itself.
/// </summary>
internal sealed class DesktopBackdropCaptureService : IDisposable
{
    public const double PaddingDip = 40.0;

    private const int ActiveIntervalMs = 16;         // 60 fps while pointer over dock or pixels changing
    private const int BatteryActiveIntervalMs = 33;  // 30 fps cap in Battery Saver mode
    private const int IdleIntervalMs = 100;          // 10 fps probe-only check when static (0 GPU uploads)
    private const int BatteryIdleIntervalMs = 250;   // 4 fps probe-only check in Battery Saver mode
    private const int PopupIdleIntervalMs = 250;     // 4 fps check for popups/launcher (frozen unless background changes)
    private const int IdleFrameThreshold = 10;
    private const int ProbeCount = 48;

    private readonly Window _ownerWindow;
    private readonly Func<NativeMethods.RECT?> _getTargetScreenRectPx;
    private readonly bool _freezeOnOpenMode;
    private readonly DispatcherTimer _timer;
    private readonly byte[] _lastProbes = new byte[ProbeCount * 3];

    private IntPtr _excludedHwnd;
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldObj;
    private IntPtr _dibBits;
    private int _capWidth;
    private int _capHeight;
    private WriteableBitmap? _writeableBitmap;

    private bool _hasLastProbes;
    private bool _pointerOver;
    private Models.PerformanceMode _performanceMode = Models.PerformanceMode.Auto;
    private Color _lastAverageColor;
    private int _unchangedFrames;
    private bool _isRunning;
    private bool _disposed;

    public bool IsRunning => _isRunning;

    public void SetPerformanceMode(Models.PerformanceMode mode)
    {
        _performanceMode = mode;
        if (_isRunning && !_freezeOnOpenMode)
        {
            int target = _unchangedFrames >= IdleFrameThreshold && !_pointerOver
                ? GetIdleIntervalMs()
                : GetActiveIntervalMs();
            _timer.Interval = TimeSpan.FromMilliseconds(target);
        }
    }

    private bool IsBatteryThrottleActive() =>
        _performanceMode == Models.PerformanceMode.BatterySaver
        || (_performanceMode == Models.PerformanceMode.Auto && GlassWindowHelper.IsBatterySaverActive());

    private int GetActiveIntervalMs() =>
        _freezeOnOpenMode ? PopupIdleIntervalMs : (IsBatteryThrottleActive() ? BatteryActiveIntervalMs : ActiveIntervalMs);

    private int GetIdleIntervalMs() =>
        _freezeOnOpenMode ? PopupIdleIntervalMs : (IsBatteryThrottleActive() ? BatteryIdleIntervalMs : IdleIntervalMs);

    public event Action<LiquidBackdropFrame>? FrameUpdated;
    public event Action<string>? CaptureFailed;

    public DesktopBackdropCaptureService(
        Window ownerWindow,
        Func<NativeMethods.RECT?> getTargetScreenRectPx,
        bool freezeOnOpenMode = false)
    {
        _ownerWindow = ownerWindow;
        _getTargetScreenRectPx = getTargetScreenRectPx;
        _freezeOnOpenMode = freezeOnOpenMode;

        _timer = new DispatcherTimer(DispatcherPriority.Render, ownerWindow.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(_freezeOnOpenMode ? PopupIdleIntervalMs : ActiveIntervalMs)
        };
        _timer.Tick += OnCaptureTick;
    }

    /// <summary>
    /// Computes the +40 px padded capture rect clamped to the monitor bounds,
    /// plus the normalized UV offset & scale of the pill inside that padded texture.
    /// </summary>
    internal static (NativeMethods.RECT PaddedRect, Point UvOffset, Size UvScale) ComputePaddedCaptureRect(
        NativeMethods.RECT pillRect,
        NativeMethods.RECT monitorBounds,
        int padPx)
    {
        int pad = Math.Max(0, padPx);
        int left = Math.Max(monitorBounds.Left, pillRect.Left - pad);
        int top = Math.Max(monitorBounds.Top, pillRect.Top - pad);
        int right = Math.Min(monitorBounds.Right, pillRect.Right + pad);
        int bottom = Math.Min(monitorBounds.Bottom, pillRect.Bottom + pad);

        if (right <= left) right = left + Math.Max(1, pillRect.Width);
        if (bottom <= top) bottom = top + Math.Max(1, pillRect.Height);

        var padded = new NativeMethods.RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        double padW = Math.Max(1, padded.Width);
        double padH = Math.Max(1, padded.Height);

        var uvOffset = new Point(
            Math.Clamp((pillRect.Left - padded.Left) / padW, 0.0, 1.0),
            Math.Clamp((pillRect.Top - padded.Top) / padH, 0.0, 1.0));
        var uvScale = new Size(
            Math.Clamp(pillRect.Width / padW, 0.01, 1.0),
            Math.Clamp(pillRect.Height / padH, 0.01, 1.0));

        return (padded, uvOffset, uvScale);
    }

    public void SetPointerOver(bool isOver)
    {
        _pointerOver = isOver;
        if (isOver && _isRunning && !_freezeOnOpenMode)
        {
            WakeActiveCadence();
        }
    }

    public bool TryStart()
    {
        if (_disposed) return false;
        if (_isRunning)
        {
            _hasLastProbes = false;
            WakeActiveCadence();
            return true;
        }

        var appCfg = (Application.Current as App)?.SettingsService?.Current.Appearance;
        if (GlassWindowHelper.GetAutomaticFallbackReason(appCfg) is not null)
        {
            return false;
        }

        IntPtr hwnd = new WindowInteropHelper(_ownerWindow).Handle;
        if (hwnd == IntPtr.Zero) return false;

        if (!NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE))
        {
            int err = Marshal.GetLastWin32Error();
            GlassWindowHelper.RecordRuntimeFallback($"WDA_EXCLUDEFROMCAPTURE unavailable (err={err})");
            return false;
        }

        _excludedHwnd = hwnd;
        _isRunning = true;
        _hasLastProbes = false;
        _unchangedFrames = 0;
        _timer.Interval = TimeSpan.FromMilliseconds(GetActiveIntervalMs());
        _timer.Start();

        CaptureOnce(forceUpload: true);
        return _isRunning;
    }

    public void Stop()
    {
        if (!_isRunning) return;
        _isRunning = false;
        _pointerOver = false;
        _timer.Stop();

        if (_excludedHwnd != IntPtr.Zero)
        {
            try
            {
                NativeMethods.SetWindowDisplayAffinity(_excludedHwnd, NativeMethods.WDA_NONE);
            }
            catch
            {
                // Ignore if window is already closing.
            }
            _excludedHwnd = IntPtr.Zero;
        }
    }

    public void WakeActiveCadence()
    {
        if (!_isRunning) return;
        _unchangedFrames = 0;
        int targetMs = GetActiveIntervalMs();
        if (_timer.Interval.TotalMilliseconds > targetMs)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(targetMs);
        }
    }

    public void ForceRecaptureOnce()
    {
        if (!_isRunning) return;
        _hasLastProbes = false;
        CaptureOnce(forceUpload: true);
    }

    /// <summary>
    /// Captures a single native-resolution padded frame directly (used for transient tooltips
    /// that open, freeze their glass backdrop, and close without running a background timer).
    /// </summary>
    public static LiquidBackdropFrame? CaptureSingleSnapshot(Window? excludeWindow, NativeMethods.RECT pillRect, double dpiX, double dpiY)
    {
        if (pillRect.Width < 4 || pillRect.Height < 4) return null;

        IntPtr hwnd = excludeWindow is not null ? new WindowInteropHelper(excludeWindow).Handle : IntPtr.Zero;
        bool excluded = false;
        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr dib = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            if (hwnd != IntPtr.Zero)
            {
                excluded = NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
            }

            var monBounds = GetMonitorBoundsForRect(pillRect);
            int padPx = (int)Math.Round(PaddingDip * Math.Max(dpiX, dpiY));
            var (padded, uvOffset, uvScale) = ComputePaddedCaptureRect(pillRect, monBounds, padPx);

            int w = Math.Clamp(padded.Width, 8, 2560);
            int h = Math.Clamp(padded.Height, 8, 1440);

            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;

            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;

            var bmi = CreateTopDownBmi(w, h);
            dib = NativeMethods.CreateDIBSection(memDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) return null;

            oldObj = NativeMethods.SelectObject(memDc, dib);
            if (!NativeMethods.BitBlt(memDc, 0, 0, w, h, screenDc, padded.Left, padded.Top, NativeMethods.SRCCOPY))
            {
                return null;
            }

            var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
            int stride = w * 4;
            wb.WritePixels(new Int32Rect(0, 0, w, h), bits, stride * h, stride);
            wb.Freeze();

            Color avg = SampleAverageColor(bits, w * h);
            return new LiquidBackdropFrame(wb, avg, uvOffset, uvScale, new Size(w / dpiX, h / dpiY));
        }
        catch
        {
            return null;
        }
        finally
        {
            if (memDc != IntPtr.Zero && oldObj != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldObj);
            if (dib != IntPtr.Zero) NativeMethods.DeleteObject(dib);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            if (excluded && hwnd != IntPtr.Zero)
            {
                try { NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_NONE); } catch { }
            }
        }
    }

    private void OnCaptureTick(object? sender, EventArgs e) => CaptureOnce(forceUpload: false);

    private void CaptureOnce(bool forceUpload)
    {
        if (_disposed || !_isRunning) return;

        if (GlassWindowHelper.IsBatterySaverActive() || !GlassWindowHelper.IsSystemTransparencyEnabled() || !_ownerWindow.IsVisible)
        {
            Stop();
            CaptureFailed?.Invoke("Battery saver, transparency disabled, or hidden window");
            return;
        }

        NativeMethods.RECT? maybePill = _getTargetScreenRectPx();
        if (!maybePill.HasValue) return;

        var pillRect = maybePill.Value;
        if (pillRect.Width < 8 || pillRect.Height < 8) return;

        var dpi = VisualTreeHelper.GetDpi(_ownerWindow);
        double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var monBounds = GetMonitorBoundsForRect(pillRect);
        int padPx = (int)Math.Round(PaddingDip * Math.Max(dpiX, dpiY));
        var (paddedRect, uvOffset, uvScale) = ComputePaddedCaptureRect(pillRect, monBounds, padPx);

        int capW = Math.Clamp(paddedRect.Width, 8, 3840);
        int capH = Math.Clamp(paddedRect.Height, 8, 2160);

        IntPtr screenDc = IntPtr.Zero;
        try
        {
            EnsureCaptureSurface(capW, capH);
            if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero || _writeableBitmap is null)
            {
                return;
            }

            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;

            // Direct 1:1 native-resolution BitBlt (no downscale, no CPU blur, zero managed allocation)
            bool ok = NativeMethods.BitBlt(
                _memDc, 0, 0, capW, capH,
                screenDc, paddedRect.Left, paddedRect.Top,
                NativeMethods.SRCCOPY);

            if (!ok)
            {
                Stop();
                CaptureFailed?.Invoke("BitBlt capture failed");
                return;
            }

            // Probe 48 evenly-spaced pixels directly in unmanaged DIB memory (~2 microseconds)
            int pixelCount = capW * capH;
            int step = Math.Max(1, pixelCount / ProbeCount);
            int changedProbes = 0;
            long sumR = 0, sumG = 0, sumB = 0;
            int probeIdx = 0;

            for (int px = 0; px < pixelCount && probeIdx < ProbeCount; px += step)
            {
                int bgra = Marshal.ReadInt32(_dibBits, px * 4);
                byte b = (byte)(bgra & 0xFF);
                byte g = (byte)((bgra >> 8) & 0xFF);
                byte r = (byte)((bgra >> 16) & 0xFF);

                sumB += b;
                sumG += g;
                sumR += r;

                int pOff = probeIdx * 3;
                if (_hasLastProbes)
                {
                    int delta = Math.Abs(b - _lastProbes[pOff])
                        + Math.Abs(g - _lastProbes[pOff + 1])
                        + Math.Abs(r - _lastProbes[pOff + 2]);
                    if (delta > 16) changedProbes++;
                }

                _lastProbes[pOff] = b;
                _lastProbes[pOff + 1] = g;
                _lastProbes[pOff + 2] = r;
                probeIdx++;
            }

            bool pixelsChanged = forceUpload || !_hasLastProbes || changedProbes >= 2;
            if (!pixelsChanged)
            {
                _unchangedFrames++;
                int idleMs = GetIdleIntervalMs();
                if (!_pointerOver && _unchangedFrames >= IdleFrameThreshold && _timer.Interval.TotalMilliseconds < idleMs)
                {
                    _timer.Interval = TimeSpan.FromMilliseconds(idleMs);
                }
                return;
            }

            _hasLastProbes = true;
            _unchangedFrames = 0;
            int activeMs = GetActiveIntervalMs();
            if (_timer.Interval.TotalMilliseconds > activeMs)
            {
                _timer.Interval = TimeSpan.FromMilliseconds(activeMs);
            }

            int stride = capW * 4;
            _writeableBitmap.WritePixels(new Int32Rect(0, 0, capW, capH), _dibBits, stride * capH, stride);

            if (probeIdx > 0)
            {
                _lastAverageColor = Color.FromRgb(
                    (byte)(sumR / probeIdx),
                    (byte)(sumG / probeIdx),
                    (byte)(sumB / probeIdx));
            }

            var frame = new LiquidBackdropFrame(
                _writeableBitmap,
                _lastAverageColor,
                uvOffset,
                uvScale,
                new Size(capW / dpiX, capH / dpiY));

            FrameUpdated?.Invoke(frame);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Liquid Glass capture paused: {ex.Message}");
            Stop();
            CaptureFailed?.Invoke(ex.Message);
        }
        finally
        {
            if (screenDc != IntPtr.Zero)
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    private static NativeMethods.RECT GetMonitorBoundsForRect(NativeMethods.RECT rect)
    {
        var center = new NativeMethods.POINT { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
        IntPtr hMon = NativeMethods.MonitorFromPoint(center, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMon != IntPtr.Zero)
        {
            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (NativeMethods.GetMonitorInfo(hMon, ref info))
            {
                return info.rcMonitor;
            }
        }

        return WindowBackdropHelper.GetPrimaryMonitorRects().MonitorBoundsPx;
    }

    private static Color SampleAverageColor(IntPtr dibBits, int pixelCount)
    {
        int step = Math.Max(1, pixelCount / ProbeCount);
        long sumR = 0, sumG = 0, sumB = 0;
        int count = 0;
        for (int px = 0; px < pixelCount && count < ProbeCount; px += step)
        {
            int bgra = Marshal.ReadInt32(dibBits, px * 4);
            sumB += bgra & 0xFF;
            sumG += (bgra >> 8) & 0xFF;
            sumR += (bgra >> 16) & 0xFF;
            count++;
        }
        return count > 0
            ? Color.FromRgb((byte)(sumR / count), (byte)(sumG / count), (byte)(sumB / count))
            : Color.FromRgb(0x40, 0x44, 0x52);
    }

    private static NativeMethods.BITMAPINFO CreateTopDownBmi(int width, int height) => new()
    {
        bmiHeader = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // top-down DIB
            biPlanes = 1,
            biBitCount = 32,
            biCompression = NativeMethods.BI_RGB
        }
    };

    private void EnsureCaptureSurface(int width, int height)
    {
        if (_capWidth == width && _capHeight == height && _memDc != IntPtr.Zero && _writeableBitmap is not null)
        {
            return;
        }

        ReleaseGdiResources();

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;

        try
        {
            _memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero) return;

            var bmi = CreateTopDownBmi(width, height);
            _dibBitmap = NativeMethods.CreateDIBSection(_memDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
            if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                ReleaseGdiResources();
                return;
            }

            _oldObj = NativeMethods.SelectObject(_memDc, _dibBitmap);
            _capWidth = width;
            _capHeight = height;
            _writeableBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            _hasLastProbes = false;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseGdiResources()
    {
        if (_memDc != IntPtr.Zero && _oldObj != IntPtr.Zero)
        {
            NativeMethods.SelectObject(_memDc, _oldObj);
            _oldObj = IntPtr.Zero;
        }

        if (_dibBitmap != IntPtr.Zero)
        {
            NativeMethods.DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }

        if (_memDc != IntPtr.Zero)
        {
            NativeMethods.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }

        _dibBits = IntPtr.Zero;
        _capWidth = 0;
        _capHeight = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        ReleaseGdiResources();
        _writeableBitmap = null;
    }
}
