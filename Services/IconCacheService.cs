using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GlassDock.Core;
using GlassDock.Models;

namespace GlassDock.Services;

/// <summary>
/// Asynchronously extracts and caches crisp, DPI-ready icons for .exe, .lnk,
/// folders, shell virtual paths (Recycle Bin), and UWP AppsFolder entries.
/// Runs Shell COM extraction on a dedicated passive STA worker (0% idle CPU)
/// and freezes every ImageSource so it can be shared safely on the UI thread.
/// </summary>
public sealed class IconCacheService : IDisposable
{
    private const int DefaultExtractSizePx = 96;
    private static readonly HttpClient FaviconHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    private readonly ConcurrentDictionary<string, ImageSource> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<IconWorkItem> _queue = new();
    private readonly Thread _staWorker;
    private bool _disposed;

    private sealed record IconWorkItem(
        string Path,
        string DisplayName,
        int SizePx,
        TaskCompletionSource<ImageSource> Completion);

    public IconCacheService()
    {
        _staWorker = new Thread(RunStaWorker)
        {
            Name = "GlassDock.IconLoader.STA",
            IsBackground = true
        };
        _staWorker.SetApartmentState(ApartmentState.STA);
        _staWorker.Start();
    }

    /// <summary>
    /// Resolves icon for any DockItemType, honoring CustomIcon (image file or "glyph:\uXXXX"),
    /// Website favicon fetch (async + cached + frozen), Shell icons, or crisp vector fallback.
    /// </summary>
    public async Task<ImageSource> GetItemIconAsync(
        DockItemType itemType,
        string? targetPath,
        string? iconPath,
        string? customIcon,
        string displayName,
        int sizePx = DefaultExtractSizePx)
    {
        // 1. Custom glyph icon ("glyph:\uE713")
        if (!string.IsNullOrWhiteSpace(customIcon) && customIcon.StartsWith("glyph:", StringComparison.OrdinalIgnoreCase))
        {
            string glyph = customIcon["glyph:".Length..];
            string key = $"glyph|{glyph}|{displayName}";
            return _cache.GetOrAdd(key, _ => CreateGlyphTileIcon(glyph, displayName));
        }

        // 2. Custom image file (.png / .ico / .jpg / .bmp)
        if (!string.IsNullOrWhiteSpace(customIcon))
        {
            string expanded = Environment.ExpandEnvironmentVariables(customIcon.Trim());
            if (File.Exists(expanded))
            {
                string key = $"custom|{expanded}|{sizePx}";
                if (_cache.TryGetValue(key, out var cachedImg)) return cachedImg;

                var loaded = await Task.Run(() => TryLoadImageFileFrozen(expanded, sizePx)).ConfigureAwait(false);
                if (loaded is not null)
                {
                    _cache[key] = loaded;
                    return loaded;
                }
            }
        }

        // 3. Website favicon
        if (itemType == DockItemType.Website && !string.IsNullOrWhiteSpace(targetPath))
        {
            string key = $"favicon|{targetPath.Trim()}";
            if (_cache.TryGetValue(key, out var cachedFav)) return cachedFav;

            var fav = await TryLoadWebsiteFaviconAsync(targetPath.Trim()).ConfigureAwait(false);
            var resolved = fav ?? CreateGlyphTileIcon("\uE774", displayName); // Globe fallback
            _cache[key] = resolved;
            return resolved;
        }

        // 4. Shell shortcuts (ms-settings:...) get crisp Fluent glyphs when no explicit IconPath is provided
        if (itemType == DockItemType.ShellTarget
            && string.IsNullOrWhiteSpace(iconPath)
            && !string.IsNullOrWhiteSpace(targetPath)
            && targetPath.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
        {
            string glyph = ResolveSettingsGlyph(targetPath);
            string key = $"shellglyph|{glyph}|{displayName}";
            return _cache.GetOrAdd(key, _ => CreateGlyphTileIcon(glyph, displayName));
        }

        // 5. Standard Shell extraction (.exe, .lnk, folders, UWP shell:AppsFolder\..., Recycle Bin)
        string src = !string.IsNullOrWhiteSpace(iconPath) ? iconPath : (targetPath ?? string.Empty);
        if (itemType == DockItemType.StoreApp
            && !string.IsNullOrWhiteSpace(src)
            && !src.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            && !File.Exists(Environment.ExpandEnvironmentVariables(src)))
        {
            src = "shell:AppsFolder\\" + src;
        }

        return await GetIconAsync(src, displayName, sizePx).ConfigureAwait(false);
    }

    private static BitmapImage? TryLoadImageFileFrozen(string path, int sizePx)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = sizePx;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<ImageSource?> TryLoadWebsiteFaviconAsync(string url)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme is not ("http" or "https")) return null;

            string favUrl = $"https://www.google.com/s2/favicons?sz=64&domain={Uri.EscapeDataString(uri.Host)}";
            byte[] bytes = await FaviconHttp.GetByteArrayAsync(favUrl).ConfigureAwait(false);
            if (bytes.Length < 32) return null;

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 64;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveSettingsGlyph(string uri)
    {
        string lower = uri.ToLowerInvariant();
        if (lower.Contains("wifi")) return "\uE701";
        if (lower.Contains("bluetooth")) return "\uE702";
        if (lower.Contains("display")) return "\uE7F4";
        if (lower.Contains("sound")) return "\uE767";
        if (lower.Contains("appsfeatures")) return "\uE74C";
        if (lower.Contains("windowsupdate")) return "\uE895";
        return "\uE713";
    }

    public static ImageSource CreateGlyphTileIcon(string glyph, string displayName)
    {
        int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(displayName ?? glyph);
        Color[] palette =
        [
            Color.FromRgb(0x0A, 0x84, 0xFF),
            Color.FromRgb(0x5E, 0x5C, 0xE6),
            Color.FromRgb(0x30, 0xD1, 0x58),
            Color.FromRgb(0xFF, 0x9F, 0x0A),
            Color.FromRgb(0xFF, 0x37, 0x5F),
            Color.FromRgb(0x32, 0xAD, 0xE6)
        ];

        Color baseColor = palette[Math.Abs(hash) % palette.Length];
        Color topColor = Color.FromRgb(
            (byte)Math.Min(255, baseColor.R + 28),
            (byte)Math.Min(255, baseColor.G + 28),
            (byte)Math.Min(255, baseColor.B + 28));

        var bgBrush = new LinearGradientBrush(topColor, baseColor, 90.0);
        bgBrush.Freeze();

        var borderPen = new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), 1.5);
        borderPen.Brush.Freeze();
        borderPen.Freeze();

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRoundedRectangle(bgBrush, borderPen, new Rect(4, 4, 88, 88), 20, 20);

            var formatted = new FormattedText(
                glyph,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                44,
                Brushes.White,
                1.0);

            double x = (96 - formatted.Width) / 2.0;
            double y = (96 - formatted.Height) / 2.0;
            dc.DrawText(formatted, new Point(x, y));
        }

        group.Freeze();
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    public Task<ImageSource> GetIconAsync(string? path, string displayName, int sizePx = DefaultExtractSizePx)
    {
        string normalizedPath = string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : Environment.ExpandEnvironmentVariables(path.Trim());

        string cacheKey = $"{normalizedPath}|{sizePx}|{displayName}";

        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            return Task.FromResult(cached);
        }

        if (_disposed || _queue.IsAddingCompleted)
        {
            return Task.FromResult(CreateFallbackTileIcon(displayName));
        }

        var tcs = new TaskCompletionSource<ImageSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(new IconWorkItem(normalizedPath, displayName, sizePx, tcs));
        }
        catch (InvalidOperationException)
        {
            return Task.FromResult(CreateFallbackTileIcon(displayName));
        }

        return tcs.Task;
    }

    public void Clear() => _cache.Clear();

    private void RunStaWorker()
    {
        foreach (var item in _queue.GetConsumingEnumerable())
        {
            try
            {
                string cacheKey = $"{item.Path}|{item.SizePx}|{item.DisplayName}";

                if (_cache.TryGetValue(cacheKey, out var existing))
                {
                    item.Completion.TrySetResult(existing);
                    continue;
                }

                ImageSource icon = ExtractIconSafe(item.Path, item.DisplayName, item.SizePx);
                _cache[cacheKey] = icon;
                item.Completion.TrySetResult(icon);
            }
            catch (Exception ex)
            {
                Logger.Error($"Icon extraction failed for '{item.Path}'.", ex);
                item.Completion.TrySetResult(CreateFallbackTileIcon(item.DisplayName));
            }
        }
    }

    private static ImageSource ExtractIconSafe(string path, string displayName, int sizePx)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            // 1. Primary: Shell Item Image Factory (crisp 96px icons for exe, lnk, folders, shell:*, UWP)
            var shellIcon = TryExtractViaShellItemImageFactory(path, sizePx);
            if (shellIcon is not null)
            {
                return shellIcon;
            }

            // 2. Fallback: Classic SHGetFileInfo HICON extraction
            var shfiIcon = TryExtractViaShGetFileInfo(path, sizePx);
            if (shfiIcon is not null)
            {
                return shfiIcon;
            }
        }

        // 3. Guaranteed visual fallback
        return CreateFallbackTileIcon(displayName);
    }

    private static ImageSource? TryExtractViaShellItemImageFactory(string path, int sizePx)
    {
        NativeMethods.IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;

        try
        {
            int hr = NativeMethods.SHCreateItemFromParsingName(
                path,
                IntPtr.Zero,
                in NativeMethods.IID_IShellItemImageFactory,
                out factory);

            if (hr != 0 || factory is null)
            {
                return null;
            }

            hr = factory.GetImage(
                new NativeMethods.SIZE(sizePx, sizePx),
                NativeMethods.SIIGBF.SIIGBF_ICONONLY | NativeMethods.SIIGBF.SIIGBF_BIGGERSIZEOK,
                out hBitmap);

            if (hr != 0 || hBitmap == IntPtr.Zero)
            {
                return null;
            }

            return ConvertHBitmapToFrozenBitmapSource(hBitmap);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(hBitmap);
            }

            if (factory is not null)
            {
                Marshal.ReleaseComObject(factory);
            }
        }
    }

    private static BitmapSource? ConvertHBitmapToFrozenBitmapSource(IntPtr hBitmap)
    {
        if (NativeMethods.GetObject(hBitmap, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bm) == 0)
        {
            return null;
        }

        int width = bm.bmWidth;
        int height = bm.bmHeight;
        if (width <= 0 || height <= 0) return null;

        int stride = width * 4;
        byte[] pixels = new byte[stride * height];

        var bmi = new NativeMethods.BITMAPINFO
        {
            bmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // Negative height = top-down DIB matching WPF
                biPlanes = 1,
                biBitCount = 32,
                biCompression = NativeMethods.BI_RGB
            }
        };

        IntPtr hdc = NativeMethods.GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return null;

        try
        {
            int lines = NativeMethods.GetDIBits(
                hdc,
                hBitmap,
                0,
                (uint)height,
                pixels,
                ref bmi,
                NativeMethods.DIB_RGB_COLORS);

            if (lines == 0) return null;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
        }

        // Inspect alpha channel to choose Bgra32 vs Pbgra32 accurately and detect legacy 0-alpha icons.
        bool hasAnyAlpha = false;
        bool hasAnyColor = false;
        bool exceedsAlpha = false;

        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte b = pixels[i];
            byte g = pixels[i + 1];
            byte r = pixels[i + 2];
            byte a = pixels[i + 3];

            if (a > 0)
            {
                hasAnyAlpha = true;
                if (b > a || g > a || r > a)
                {
                    exceedsAlpha = true;
                }
            }

            if (b != 0 || g != 0 || r != 0)
            {
                hasAnyColor = true;
            }
        }

        // Legacy 24-bit icon with no alpha channel -> fall through to HICON path for proper mask transparency.
        if (!hasAnyAlpha && hasAnyColor)
        {
            return null;
        }

        PixelFormat format = exceedsAlpha ? PixelFormats.Bgra32 : PixelFormats.Pbgra32;

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            format,
            null,
            pixels,
            stride);

        bitmap.Freeze();
        return bitmap;
    }

    private static ImageSource? TryExtractViaShGetFileInfo(string path, int sizePx)
    {
        var shfi = new NativeMethods.SHFILEINFO();
        uint flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;

        if (!File.Exists(path) && !Directory.Exists(path) && !path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            flags |= NativeMethods.SHGFI_USEFILEATTRIBUTES;
        }

        IntPtr result = NativeMethods.SHGetFileInfo(
            path,
            NativeMethods.FILE_ATTRIBUTE_NORMAL,
            ref shfi,
            (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
            flags);

        if (result == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                shfi.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(sizePx, sizePx));

            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(shfi.hIcon);
        }
    }

    private static ImageSource CreateFallbackTileIcon(string displayName)
    {
        string letter = string.IsNullOrWhiteSpace(displayName)
            ? "?"
            : displayName.Trim()[0].ToString().ToUpperInvariant();

        // Deterministic soft accent hue per app name
        int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(displayName ?? string.Empty);
        Color[] palette =
        [
            Color.FromRgb(0x3B, 0x82, 0xF6),
            Color.FromRgb(0x63, 0x66, 0xF1),
            Color.FromRgb(0x10, 0xB9, 0x81),
            Color.FromRgb(0xF5, 0x9E, 0x0B),
            Color.FromRgb(0xEC, 0x48, 0x99),
            Color.FromRgb(0x06, 0xB6, 0xD4)
        ];

        Color baseColor = palette[Math.Abs(hash) % palette.Length];
        Color topColor = Color.FromRgb(
            (byte)Math.Min(255, baseColor.R + 28),
            (byte)Math.Min(255, baseColor.G + 28),
            (byte)Math.Min(255, baseColor.B + 28));

        var bgBrush = new LinearGradientBrush(topColor, baseColor, 90.0);
        bgBrush.Freeze();

        var borderPen = new Pen(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), 1.5);
        borderPen.Brush.Freeze();
        borderPen.Freeze();

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRoundedRectangle(bgBrush, borderPen, new Rect(4, 4, 88, 88), 20, 20);

            var formatted = new FormattedText(
                letter,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                44,
                Brushes.White,
                1.0);

            double x = (96 - formatted.Width) / 2.0;
            double y = (96 - formatted.Height) / 2.0;
            dc.DrawText(formatted, new Point(x, y));
        }

        group.Freeze();
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        try
        {
            _staWorker.Join(TimeSpan.FromMilliseconds(500));
        }
        catch
        {
            // Ignore shutdown join exceptions.
        }
        _queue.Dispose();
        _cache.Clear();
    }
}
