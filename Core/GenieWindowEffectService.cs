using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using GlassDock.Models;

namespace GlassDock.Core;

/// <summary>
/// Experimental Phase 2 macOS-style Genie Window Effect (OFF by default):
/// - Captures a window via PrintWindow(PW_RENDERFULLCONTENT) into a frozen BitmapSource.
/// - Displays a temporary click-through topmost WPF Viewport3D overlay with a 20x28 MeshGeometry3D
///   deforming along a cubic funnel curve toward/from the matching dock icon's center (~410ms, 60fps).
/// - Overlay is created on demand and closed/disposed immediately when finished (0% idle CPU).
/// - While enabled, disables Windows' native minimize animation (SPI_SETANIMATION iMinAnimate=0)
///   and guarantees restoration of the user's original setting on toggle off, exit, or crash.
/// - Maintains a tiny debounced half-res cache of foreground windows (only while enabled)
///   for smooth close animations from an app's own X button.
/// </summary>
internal sealed class GenieWindowEffectService : IDisposable
{
    private const int GridCols = 20;
    private const int GridRows = 28;
    private const double DurationMs = 410.0;
    private const int MaxCachedWindows = 6;

    private static readonly object SystemAnimLock = new();
    private static bool _savedOriginalMinAnimate;
    private static int _originalMinAnimate = 1;
    private static bool _disabledByUs;

    private sealed record CachedSnapshot(BitmapSource Bitmap, NativeMethods.RECT RectPx, DateTime CapturedUtc);

    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<IntPtr, CachedSnapshot> _snapshotCache = [];
    private readonly DispatcherTimer _cacheDebounceTimer;

    private IntPtr _pendingCacheHwnd;
    private bool _enabled;
    private bool _disposed;

    public bool IsEnabled => _enabled;

    public GenieWindowEffectService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _cacheDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(650)
        };
        _cacheDebounceTimer.Tick += OnCacheDebounceTick;
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed) return;
        if (_enabled == enabled) return;
        _enabled = enabled;

        if (_enabled)
        {
            DisableSystemMinAnimate();
        }
        else
        {
            _cacheDebounceTimer.Stop();
            _snapshotCache.Clear();
            RestoreSystemMinAnimate();
        }
    }

    /// <summary>
    /// Schedules a debounced half-resolution snapshot of the current foreground window
    /// (runs ONLY while ExperimentalGenieEffect is enabled).
    /// </summary>
    public void NotifyForegroundWindow(IntPtr hwnd)
    {
        if (_disposed || !_enabled || hwnd == IntPtr.Zero) return;
        _pendingCacheHwnd = hwnd;
        _cacheDebounceTimer.Stop();
        _cacheDebounceTimer.Start();
    }

    public void RemoveCachedSnapshot(IntPtr hwnd) => _snapshotCache.Remove(hwnd);

    private void OnCacheDebounceTick(object? sender, EventArgs e)
    {
        _cacheDebounceTimer.Stop();
        if (_disposed || !_enabled || _pendingCacheHwnd == IntPtr.Zero) return;

        IntPtr hwnd = _pendingCacheHwnd;
        if (!NativeMethods.IsWindow(hwnd) || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
            return;

        // Skip elevated or tiny windows
        var (elevated, _) = ElevationHelper.InspectWindowElevation(hwnd);
        if (elevated && !ElevationHelper.IsCurrentProcessElevated) return;

        if (!NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Width < 140 || rect.Height < 90)
            return;

        var bmp = CaptureWindowBitmap(hwnd, rect, halfRes: true);
        if (bmp is null) return;

        _snapshotCache[hwnd] = new CachedSnapshot(bmp, rect, DateTime.UtcNow);
        if (_snapshotCache.Count > MaxCachedWindows)
        {
            var oldest = _snapshotCache.OrderBy(k => k.Value.CapturedUtc).First().Key;
            _snapshotCache.Remove(oldest);
        }
    }

    /// <summary>
    /// Plays the 3D mesh Genie effect for minimize (intoDock=true), restore (intoDock=false),
    /// dock-initiated close (intoDock=true), or cached X-button close (useCacheOnly=true).
    /// Returns true if animation started; false if skipped cleanly.
    /// </summary>
    public bool TryPlayGenie(
        IntPtr hwnd,
        Point dockIconCenterPx,
        DockPosition dockPosition,
        bool intoDock,
        bool isAutoHidden,
        bool useCacheOnly = false)
    {
        if (_disposed || !_enabled || isAutoHidden || !GlassWindowHelper.AreAnimationsEnabled())
            return false;

        if (hwnd == IntPtr.Zero) return false;

        if (!useCacheOnly)
        {
            var (elevated, _) = ElevationHelper.InspectWindowElevation(hwnd);
            if (elevated && !ElevationHelper.IsCurrentProcessElevated) return false;
        }

        BitmapSource? bitmap = null;
        NativeMethods.RECT winRect = default;

        if (!useCacheOnly && NativeMethods.IsWindow(hwnd))
        {
            if (TryGetNormalOrCurrentRect(hwnd, out winRect) && winRect.Width >= 140 && winRect.Height >= 90)
            {
                bitmap = CaptureWindowBitmap(hwnd, winRect, halfRes: false);
            }
        }

        // Fall back to recent cached foreground snapshot (essential for X-button close or post-minimize)
        if (bitmap is null && _snapshotCache.TryGetValue(hwnd, out var cached))
        {
            if ((DateTime.UtcNow - cached.CapturedUtc).TotalSeconds <= 45)
            {
                bitmap = cached.Bitmap;
                if (winRect.Width < 140 || winRect.Height < 90) winRect = cached.RectPx;
            }
        }

        if (bitmap is null || winRect.Width < 140 || winRect.Height < 90)
        {
            return false;
        }

        try
        {
            var overlay = new GenieMeshOverlayWindow(bitmap, winRect, dockIconCenterPx, dockPosition, intoDock, DurationMs);
            overlay.StartAnimation();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Genie overlay skipped: {ex.Message}");
            return false;
        }
    }

    private static bool TryGetNormalOrCurrentRect(IntPtr hwnd, out NativeMethods.RECT rect)
    {
        rect = default;
        if (NativeMethods.IsIconic(hwnd))
        {
            var wp = new NativeMethods.WINDOWPLACEMENT { length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
            if (NativeMethods.GetWindowPlacement(hwnd, ref wp))
            {
                rect = wp.rcNormalPosition;
                return rect.Width > 0 && rect.Height > 0;
            }
            return false;
        }

        return NativeMethods.GetWindowRect(hwnd, out rect) && rect.Width > 0 && rect.Height > 0;
    }

    /// <summary>
    /// Captures a window via PrintWindow(PW_RENDERFULLCONTENT) into a frozen BitmapSource.
    /// Rejects all-black/empty captures cleanly.
    /// </summary>
    internal static BitmapSource? CaptureWindowBitmap(IntPtr hwnd, NativeMethods.RECT rect, bool halfRes)
    {
        int srcW = rect.Width;
        int srcH = rect.Height;
        if (srcW < 64 || srcH < 64 || srcW > 4096 || srcH > 2400) return null;

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;

            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = srcW,
                    biHeight = -srcH,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            hBmp = NativeMethods.CreateDIBSection(memDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
            if (hBmp == IntPtr.Zero || bits == IntPtr.Zero) return null;

            oldObj = NativeMethods.SelectObject(memDc, hBmp);
            bool ok = NativeMethods.PrintWindow(hwnd, memDc, NativeMethods.PW_RENDERFULLCONTENT);
            if (!ok) return null;

            // Verify capture is not blank/all-zero (happens on protected/DRM/minimized windows)
            int totalPx = srcW * srcH;
            int step = Math.Max(1, totalPx / 32);
            bool hasNonZero = false;
            for (int px = 0; px < totalPx; px += step)
            {
                if ((Marshal.ReadInt32(bits, px * 4) & 0x00FFFFFF) != 0)
                {
                    hasNonZero = true;
                    break;
                }
            }
            if (!hasNonZero) return null;

            var wb = new WriteableBitmap(srcW, srcH, 96, 96, PixelFormats.Bgr32, null);
            int stride = srcW * 4;
            wb.WritePixels(new Int32Rect(0, 0, srcW, srcH), bits, stride * srcH, stride);
            wb.Freeze();

            if (halfRes && srcW >= 320 && srcH >= 200)
            {
                var scaled = new TransformedBitmap(wb, new ScaleTransform(0.5, 0.5));
                scaled.Freeze();
                return scaled;
            }

            return wb;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (memDc != IntPtr.Zero && oldObj != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldObj);
            if (hBmp != IntPtr.Zero) NativeMethods.DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    #region System Minimize Animation Toggle (Crash-Safe Restore)

    private static void DisableSystemMinAnimate()
    {
        lock (SystemAnimLock)
        {
            try
            {
                if (!_savedOriginalMinAnimate)
                {
                    var current = new NativeMethods.ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.ANIMATIONINFO>() };
                    if (NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETANIMATION, current.cbSize, ref current, 0))
                    {
                        _originalMinAnimate = current.iMinAnimate;
                        _savedOriginalMinAnimate = true;
                    }
                }

                var disable = new NativeMethods.ANIMATIONINFO
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.ANIMATIONINFO>(),
                    iMinAnimate = 0
                };
                if (NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETANIMATION, disable.cbSize, ref disable, 0))
                {
                    _disabledByUs = true;
                    Logger.Info($"Disabled Windows native minimize animation for Genie effect (saved original iMinAnimate={_originalMinAnimate}).");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not modify Windows minimize animation: {ex.Message}");
            }
        }
    }

    public static void RestoreSystemMinAnimate()
    {
        lock (SystemAnimLock)
        {
            if (!_disabledByUs || !_savedOriginalMinAnimate) return;
            try
            {
                var restore = new NativeMethods.ANIMATIONINFO
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.ANIMATIONINFO>(),
                    iMinAnimate = _originalMinAnimate
                };
                NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETANIMATION, restore.cbSize, ref restore, 0);
                _disabledByUs = false;
                Logger.Info($"Restored Windows native minimize animation (iMinAnimate={_originalMinAnimate}).");
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not restore Windows minimize animation: {ex.Message}");
            }
        }
    }

    #endregion

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cacheDebounceTimer.Stop();
        _snapshotCache.Clear();
        RestoreSystemMinAnimate();
    }

    /// <summary>
    /// Click-through transparent topmost WPF Viewport3D overlay hosting a 20x28 MeshGeometry3D
    /// that animates a smooth macOS Genie funnel deformation at 60 fps and closes itself when done.
    /// </summary>
    private sealed class GenieMeshOverlayWindow : Window
    {
        private readonly NativeMethods.RECT _monBoundsPx;
        private readonly Rect _winRectDip;
        private readonly Point _iconCenterDip;
        private readonly DockPosition _dockPosition;
        private readonly bool _intoDock;
        private readonly double _durationSec;
        private readonly MeshGeometry3D _mesh;
        private readonly ImageBrush _textureBrush;
        private readonly Stopwatch _sw = new();
        private bool _running;

        public GenieMeshOverlayWindow(
            BitmapSource windowImage,
            NativeMethods.RECT winRectPx,
            Point iconCenterPx,
            DockPosition dockPosition,
            bool intoDock,
            double durationMs)
        {
            _dockPosition = dockPosition;
            _intoDock = intoDock;
            _durationSec = durationMs / 1000.0;

            var centerPt = new NativeMethods.POINT
            {
                X = (winRectPx.Left + winRectPx.Right) / 2,
                Y = (winRectPx.Top + winRectPx.Bottom) / 2
            };
            IntPtr hMon = NativeMethods.MonitorFromPoint(centerPt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            _monBoundsPx = (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref info))
                ? info.rcMonitor
                : WindowBackdropHelper.GetPrimaryMonitorRects().MonitorBoundsPx;

            // Default DPI 1.0 until source initialized; adjusted via primary monitor scale
            double dpiX = 1.0, dpiY = 1.0;
            if (Application.Current?.MainWindow is { } mw)
            {
                var dpi = VisualTreeHelper.GetDpi(mw);
                if (dpi.DpiScaleX > 0) dpiX = dpi.DpiScaleX;
                if (dpi.DpiScaleY > 0) dpiY = dpi.DpiScaleY;
            }

            double monLeftDip = _monBoundsPx.Left / dpiX;
            double monTopDip = _monBoundsPx.Top / dpiY;
            double monWidthDip = _monBoundsPx.Width / dpiX;
            double monHeightDip = _monBoundsPx.Height / dpiY;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;
            Left = monLeftDip;
            Top = monTopDip;
            Width = monWidthDip;
            Height = monHeightDip;

            _winRectDip = new Rect(
                (winRectPx.Left / dpiX) - monLeftDip,
                (winRectPx.Top / dpiY) - monTopDip,
                winRectPx.Width / dpiX,
                winRectPx.Height / dpiY);

            _iconCenterDip = new Point(
                (iconCenterPx.X / dpiX) - monLeftDip,
                (iconCenterPx.Y / dpiY) - monTopDip);

            _mesh = BuildInitialMesh();
            _textureBrush = new ImageBrush(windowImage)
            {
                Stretch = Stretch.Fill,
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox
            };

            var material = new DiffuseMaterial(_textureBrush);
            var model = new GeometryModel3D(_mesh, material) { BackMaterial = material };
            var group = new Model3DGroup();
            group.Children.Add(new AmbientLight(Colors.White));
            group.Children.Add(model);

            // Orthographic camera mapping 3D coordinates directly 1:1 to monitor DIPs (Y pointing down)
            var camera = new OrthographicCamera
            {
                Position = new Point3D(monWidthDip * 0.5, monHeightDip * 0.5, 100),
                LookDirection = new Vector3D(0, 0, -1),
                UpDirection = new Vector3D(0, -1, 0),
                Width = monWidthDip
            };

            var viewport = new Viewport3D
            {
                Camera = camera,
                IsHitTestVisible = false
            };
            viewport.Children.Add(new ModelVisual3D { Content = group });
            Content = viewport;

            UpdateMeshVertices(_intoDock ? 0.0 : 1.0);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            WindowBackdropHelper.ApplyDockWindowStyles(this, clickThrough: true);
        }

        public void StartAnimation()
        {
            Show();
            _running = true;
            _sw.Restart();
            CompositionTarget.Rendering += OnRenderFrame;
        }

        private void OnRenderFrame(object? sender, EventArgs e)
        {
            if (!_running) return;

            double rawT = Math.Clamp(_sw.Elapsed.TotalSeconds / _durationSec, 0.0, 1.0);
            // Smooth cubic ease in-out
            double eased = rawT < 0.5
                ? 4.0 * rawT * rawT * rawT
                : 1.0 - Math.Pow(-2.0 * rawT + 2.0, 3.0) / 2.0;

            double progress = _intoDock ? eased : (1.0 - eased);
            UpdateMeshVertices(progress);

            // Fade gracefully during the final 15% of entry into the dock icon
            _textureBrush.Opacity = progress > 0.85 ? Math.Clamp(1.0 - ((progress - 0.85) / 0.15), 0.0, 1.0) : 1.0;

            if (rawT >= 1.0)
            {
                _running = false;
                CompositionTarget.Rendering -= OnRenderFrame;
                try { Close(); } catch { }
            }
        }

        private static MeshGeometry3D BuildInitialMesh()
        {
            var mesh = new MeshGeometry3D();
            for (int r = 0; r <= GridRows; r++)
            {
                double v = r / (double)GridRows;
                for (int c = 0; c <= GridCols; c++)
                {
                    double u = c / (double)GridCols;
                    mesh.Positions.Add(new Point3D(0, 0, 0));
                    mesh.TextureCoordinates.Add(new Point(u, v));
                }
            }

            int stride = GridCols + 1;
            for (int r = 0; r < GridRows; r++)
            {
                for (int c = 0; c < GridCols; c++)
                {
                    int i0 = r * stride + c;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    mesh.TriangleIndices.Add(i0);
                    mesh.TriangleIndices.Add(i2);
                    mesh.TriangleIndices.Add(i1);
                    mesh.TriangleIndices.Add(i1);
                    mesh.TriangleIndices.Add(i2);
                    mesh.TriangleIndices.Add(i3);
                }
            }

            return mesh;
        }

        private void UpdateMeshVertices(double progress)
        {
            // Phase 1 (0..0.45): pinch funnel walls toward icon; Phase 2 (0.25..1.0): slide window into icon
            double funnelPhase = Math.Clamp(progress / 0.50, 0.0, 1.0);
            double slidePhase = Math.Clamp((progress - 0.22) / 0.78, 0.0, 1.0);

            double iconHalfSpan = 20.0;
            var positions = _mesh.Positions;
            int idx = 0;

            for (int r = 0; r <= GridRows; r++)
            {
                double v = r / (double)GridRows; // 0=top, 1=bottom
                for (int c = 0; c <= GridCols; c++)
                {
                    double u = c / (double)GridCols; // 0=left, 1=right

                    double x, y;
                    if (_dockPosition == DockPosition.Bottom)
                    {
                        double startTop = _winRectDip.Top;
                        double startBot = _winRectDip.Bottom;
                        double targetY = _iconCenterDip.Y;

                        double topY = Lerp(startTop, targetY, slidePhase);
                        double botY = Lerp(startBot, targetY, Math.Min(1.0, progress * 1.45));
                        y = Lerp(topY, botY, v);

                        // Normalized position along the genie funnel (0 at top, 1 at dock icon)
                        double denom = Math.Max(1.0, targetY - startTop);
                        double fy = Math.Clamp((y - startTop) / denom, 0.0, 1.0);
                        // Smooth S-curve genie neck
                        double pinch = (3.0 * fy * fy - 2.0 * fy * fy * fy) * funnelPhase;
                        pinch = Math.Clamp(pinch + (slidePhase * 0.45), 0.0, 1.0);

                        double leftEdge = Lerp(_winRectDip.Left, _iconCenterDip.X - iconHalfSpan, pinch);
                        double rightEdge = Lerp(_winRectDip.Right, _iconCenterDip.X + iconHalfSpan, pinch);
                        x = Lerp(leftEdge, rightEdge, u);
                    }
                    else
                    {
                        bool isLeft = _dockPosition == DockPosition.Left;
                        double targetX = _iconCenterDip.X;
                        double nearEdge = isLeft ? _winRectDip.Left : _winRectDip.Right;
                        double farEdge = isLeft ? _winRectDip.Right : _winRectDip.Left;

                        double curFar = Lerp(farEdge, targetX, slidePhase);
                        double curNear = Lerp(nearEdge, targetX, Math.Min(1.0, progress * 1.45));
                        x = isLeft ? Lerp(curNear, curFar, u) : Lerp(curFar, curNear, u);

                        double denom = Math.Max(1.0, Math.Abs(targetX - farEdge));
                        double fx = Math.Clamp(Math.Abs(x - farEdge) / denom, 0.0, 1.0);
                        double pinch = (3.0 * fx * fx - 2.0 * fx * fx * fx) * funnelPhase;
                        pinch = Math.Clamp(pinch + (slidePhase * 0.45), 0.0, 1.0);

                        double topEdge = Lerp(_winRectDip.Top, _iconCenterDip.Y - iconHalfSpan, pinch);
                        double botEdge = Lerp(_winRectDip.Bottom, _iconCenterDip.Y + iconHalfSpan, pinch);
                        y = Lerp(topEdge, botEdge, v);
                    }

                    positions[idx++] = new Point3D(x, y, 0);
                }
            }
        }

        private static double Lerp(double a, double b, double t) => a + ((b - a) * t);
    }
}
