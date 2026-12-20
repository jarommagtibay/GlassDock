using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GlassDock.Core;

/// <summary>
/// Samples the desktop behind a capture-excluded window. Unchanged frames
/// skip both the diffusion filter and the WPF upload.
/// </summary>
internal sealed class DesktopBackdropCaptureService : IDisposable
{
    private const int ActiveIntervalMs = 80;  // ~12.5 fps while background is changing
    private const int IdleIntervalMs = 1500;  // Ultra-lightweight idle check while desktop is static
    private const int IdleFrameThreshold = 4;
    private const int HalftoneMode = 4;   // Average adjacent pixels to reduce shimmer on text.
    private const int ProbeCount = 64;        // 64 evenly-spaced probes for noise-tolerant change detection

    private readonly Window _ownerWindow;
    private readonly Func<NativeMethods.RECT?> _getTargetScreenRectPx;
    private readonly DispatcherTimer _timer;
    private readonly byte[] _lastProbes = new byte[ProbeCount * 3];

    private IntPtr _excludedHwnd;
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldObj;
    private IntPtr _dibBits;
    private int _capWidth;
    private int _capHeight;
    private byte[]? _pixelBuffer;
    private WriteableBitmap? _writeableBitmap;

    private bool _hasLastProbes;
    private Color _lastAverageColor;
    private int _unchangedFrames;
    private bool _isRunning;
    private bool _disposed;

    private byte[] _scratch = [];
    public double DiffusionDip { get; set; }

    public bool IsRunning => _isRunning;

    public event Action<BitmapSource, Color>? FrameUpdated;
    public event Action<string>? CaptureFailed;

    public DesktopBackdropCaptureService(
        Window ownerWindow,
        Func<NativeMethods.RECT?> getTargetScreenRectPx)
    {
        _ownerWindow = ownerWindow;
        _getTargetScreenRectPx = getTargetScreenRectPx;

        _timer = new DispatcherTimer(DispatcherPriority.Render, ownerWindow.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(ActiveIntervalMs)
        };
        _timer.Tick += OnCaptureTick;
    }

    // Three separable boxes approximate a Gaussian. Sliding sums keep cost
    // independent of blur strength, with replicated edges to avoid black halos.
    internal static void Diffuse(byte[] pixels, byte[] scratch, int width, int height, int rx, int ry)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            BlurLines(pixels, scratch, width, height, 4, width * 4, rx);
            BlurLines(scratch, pixels, height, width, width * 4, 4, ry);
        }
    }

    private static void BlurLines(byte[] src, byte[] dst, int length, int lines, int stride, int pitch, int radius)
    {
        int divisor = 2 * radius + 1;
        for (int line = 0; line < lines; line++)
        {
            int start = line * pitch;
            int b = radius, g = radius, r = radius; // round to nearest
            for (int i = -radius; i <= radius; i++)
            {
                int k = start + Math.Clamp(i, 0, length - 1) * stride;
                b += src[k];
                g += src[k + 1];
                r += src[k + 2];
            }
            for (int i = 0; i < length; i++)
            {
                int k = start + i * stride;
                dst[k] = (byte)(b / divisor);
                dst[k + 1] = (byte)(g / divisor);
                dst[k + 2] = (byte)(r / divisor);
                dst[k + 3] = 255;
                int add = start + Math.Min(i + radius + 1, length - 1) * stride;
                int remove = start + Math.Max(i - radius, 0) * stride;
                b += src[add] - src[remove];
                g += src[add + 1] - src[remove + 1];
                r += src[add + 2] - src[remove + 2];
            }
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

        if (!LiquidGlassShaderEffect.IsSupported
            || GlassWindowHelper.IsBatterySaverActive()
            || GlassWindowHelper.IsHighContrastActive
            || !GlassWindowHelper.IsSystemTransparencyEnabled())
        {
            return false;
        }

        IntPtr hwnd = new WindowInteropHelper(_ownerWindow).Handle;
        if (hwnd == IntPtr.Zero) return false;

        // Exclude our window from desktop capture so we capture ONLY what is behind it (no feedback/flicker)
        if (!NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE))
        {
            int err = Marshal.GetLastWin32Error();
            Logger.Warn($"WDA_EXCLUDEFROMCAPTURE unavailable (err={err}); falling back to Tier A Frosted glass.");
            return false;
        }

        _excludedHwnd = hwnd;
        _isRunning = true;
        _hasLastProbes = false;
        _unchangedFrames = 0;
        _timer.Interval = TimeSpan.FromMilliseconds(ActiveIntervalMs);
        _timer.Start();

        // Capture first frame immediately
        CaptureOnce();
        return _isRunning;
    }

    public void Stop()
    {
        if (!_isRunning) return;
        _isRunning = false;
        _timer.Stop();

        if (_excludedHwnd != IntPtr.Zero)
        {
            try
            {
                NativeMethods.SetWindowDisplayAffinity(_excludedHwnd, NativeMethods.WDA_NONE);
            }
            catch
            {
                // Ignore if window already closing.
            }
            _excludedHwnd = IntPtr.Zero;
        }
    }

    public void WakeActiveCadence()
    {
        if (!_isRunning) return;
        _unchangedFrames = 0;
        if (_timer.Interval.TotalMilliseconds > ActiveIntervalMs)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(ActiveIntervalMs);
        }
    }

    private void OnCaptureTick(object? sender, EventArgs e) => CaptureOnce();

    private void CaptureOnce()
    {
        if (_disposed || !_isRunning) return;

        if (GlassWindowHelper.IsBatterySaverActive() || !_ownerWindow.IsVisible)
        {
            Stop();
            CaptureFailed?.Invoke("Battery saver or hidden window");
            return;
        }

        NativeMethods.RECT? maybeRect = _getTargetScreenRectPx();
        if (!maybeRect.HasValue) return;

        var rect = maybeRect.Value;
        int srcW = rect.Width;
        int srcH = rect.Height;
        if (srcW < 8 || srcH < 8) return;

        // Retain edge detail on the dock while bounding the cost of larger surfaces.
        int dstW = Math.Clamp(srcW / 3, 16, 400);
        int dstH = Math.Clamp(srcH / 3, 12, 260);

        IntPtr screenDc = IntPtr.Zero;
        try
        {
            EnsureCaptureSurface(dstW, dstH);
            if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero || _pixelBuffer is null || _writeableBitmap is null)
            {
                return;
            }

            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;

            NativeMethods.SetStretchBltMode(_memDc, HalftoneMode);
            bool ok = NativeMethods.StretchBlt(
                _memDc, 0, 0, dstW, dstH,
                screenDc, rect.Left, rect.Top, srcW, srcH,
                NativeMethods.SRCCOPY);

            if (!ok)
            {
                Stop();
                CaptureFailed?.Invoke("StretchBlt failed");
                return;
            }

            int byteCount = dstW * dstH * 4;
            Marshal.Copy(_dibBits, _pixelBuffer, 0, byteCount);

            // Noise-tolerant 64-point probe comparison + average color calculation (~5 microseconds).
            // Ignores isolated 1-pixel cursor blinks/dither while instantly reacting to real backdrop changes.
            int pixelCount = dstW * dstH;
            int step = Math.Max(1, pixelCount / ProbeCount);
            int changedProbes = 0;
            long sumR = 0, sumG = 0, sumB = 0;
            int probeIdx = 0;

            for (int px = 0; px < pixelCount && probeIdx < ProbeCount; px += step)
            {
                int off = px * 4;
                byte b = _pixelBuffer[off];
                byte g = _pixelBuffer[off + 1];
                byte r = _pixelBuffer[off + 2];

                sumB += b;
                sumG += g;
                sumR += r;

                int pOff = probeIdx * 3;
                if (_hasLastProbes)
                {
                    int delta = Math.Abs(b - _lastProbes[pOff])
                        + Math.Abs(g - _lastProbes[pOff + 1])
                        + Math.Abs(r - _lastProbes[pOff + 2]);
                    if (delta > 24) changedProbes++;
                }

                _lastProbes[pOff] = b;
                _lastProbes[pOff + 1] = g;
                _lastProbes[pOff + 2] = r;
                probeIdx++;
            }

            if (_hasLastProbes && changedProbes < 4)
            {
                _unchangedFrames++;
                if (_unchangedFrames >= IdleFrameThreshold && _timer.Interval.TotalMilliseconds < IdleIntervalMs)
                {
                    _timer.Interval = TimeSpan.FromMilliseconds(IdleIntervalMs);
                }
                return;
            }

            _hasLastProbes = true;
            _unchangedFrames = 0;
            if (_timer.Interval.TotalMilliseconds > ActiveIntervalMs)
            {
                _timer.Interval = TimeSpan.FromMilliseconds(ActiveIntervalMs);
            }

            var dpi = VisualTreeHelper.GetDpi(_ownerWindow);
            if (_scratch.Length < byteCount) _scratch = new byte[byteCount];
            Diffuse(_pixelBuffer, _scratch, dstW, dstH,
                Math.Max(1, (int)Math.Round(DiffusionDip * dpi.DpiScaleX * dstW / srcW)),
                Math.Max(1, (int)Math.Round(DiffusionDip * dpi.DpiScaleY * dstH / srcH)));

            _writeableBitmap.WritePixels(new Int32Rect(0, 0, dstW, dstH), _pixelBuffer, dstW * 4, 0);

            if (probeIdx > 0)
            {
                _lastAverageColor = Color.FromRgb(
                    (byte)(sumR / probeIdx),
                    (byte)(sumG / probeIdx),
                    (byte)(sumB / probeIdx));
            }

            FrameUpdated?.Invoke(_writeableBitmap, _lastAverageColor);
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

            var bmi = new NativeMethods.BITMAPINFO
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

            _dibBitmap = NativeMethods.CreateDIBSection(_memDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
            if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                ReleaseGdiResources();
                return;
            }

            _oldObj = NativeMethods.SelectObject(_memDc, _dibBitmap);
            _capWidth = width;
            _capHeight = height;
            _pixelBuffer = new byte[width * height * 4];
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
        _pixelBuffer = null;
        _writeableBitmap = null;
    }
}
