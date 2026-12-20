using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;
using Windows.Media.Control;

namespace GlassDock.Widgets.Media;

/// <summary>
/// Liquid-glass Spotify & Media Controls widget:
/// - 58px album art (12px radius, soft shadow) + cached blurred album-art color wash at 35% behind popup
/// - Thin 4px progress bar that smoothly thickens to 8px on hover
/// - Circular Prev (36px), Play/Pause (42px accent-filled), Next (36px) with Segoe Fluent Icons
/// - Accent-colored 3-bar dock equalizer running ONLY while playing
/// - Optional Spotify Web API OAuth PKCE integration when Client ID is configured
/// </summary>
public sealed class MediaWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Colors.Transparent);
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Colors.Transparent);
    private static readonly SolidColorBrush EqBgBrush = FreezeBrush(Color.FromArgb(0xBA, 0x0C, 0x0E, 0x14));

    private readonly DockConfig _config;
    private readonly Dispatcher _dispatcher;
    private readonly SpotifyPkceAuthService _spotifyAuth = new();
    private readonly ConcurrentDictionary<string, BitmapImage> _albumArtCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ImageSource> _blurredBackdropCache = new(StringComparer.OrdinalIgnoreCase);

    // Dock tile visuals
    private readonly Border _dockTile;
    private readonly Image _dockArtImage;
    private readonly TextBlock _dockFallbackGlyph;
    private readonly Border _eqOverlay;
    private readonly ScaleTransform[] _eqBars = new ScaleTransform[3];
    private readonly DispatcherTimer _eqTimer;
    private int _eqPhase;
    private bool _eqAnimating;
    private bool _isSuspended;

    // GSMTC state
    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private string _trackTitle = "Not Playing";
    private string _trackArtist = "Open Spotify, YouTube, or VLC";
    private string _sourceApp = string.Empty;
    private bool _isPlaying;
    private string _currentArtKey = string.Empty;
    private BitmapImage? _currentArt;
    private ImageSource? _currentBlurredArt;
    private TimeSpan _position = TimeSpan.Zero;
    private TimeSpan _duration = TimeSpan.Zero;
    private DateTimeOffset _lastTimelineUpdateUtc = DateTimeOffset.UtcNow;

    // Popup live controls
    private readonly DispatcherTimer _popupProgressTimer;
    private bool _isPopupOpen;
    private Image? _popupArtImage;
    private TextBlock? _popupFallbackGlyph;
    private TextBlock? _popupTitleText;
    private TextBlock? _popupArtistText;
    private TextBlock? _popupSourceText;
    private TextBlock? _popupPlayPauseGlyph;
    private Grid? _transportRow;
    private Grid? _timeline;
    private Border? _progressTrackBorder;
    private Border? _progressFillBorder;
    private TextBlock? _popupElapsedText;
    private TextBlock? _popupDurationText;
    private double _lastProgressRatio;
    private bool _disposed;

    public string Id => "media";
    public string Title => "Now Playing";
    public ImageSource? Icon => _currentArt;
    public string GlanceText { get; private set; } = "Media";
    public ImageSource? PopupBackdropImage => _currentBlurredArt;

    public event EventHandler? Updated;

    public MediaWidget(DockConfig config)
    {
        _config = config;
        _dispatcher = Application.Current.Dispatcher;

        _dockArtImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetBitmapScalingMode(_dockArtImage, BitmapScalingMode.HighQuality);

        _dockFallbackGlyph = new TextBlock
        {
            Text = "\uEC4F", // Segoe Fluent MusicNote
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _dockFallbackGlyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        var eqPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Height = 11
        };

        for (int i = 0; i < 3; i++)
        {
            var scale = new ScaleTransform(1.0, 0.35);
            _eqBars[i] = scale;

            var bar = new Rectangle
            {
                Width = 2.6,
                Height = 10,
                RadiusX = 1.2,
                RadiusY = 1.2,
                Margin = new Thickness(1, 0, 1, 0),
                RenderTransformOrigin = new Point(0.5, 1.0),
                RenderTransform = scale
            };
            bar.SetResourceReference(Shape.FillProperty, "AccentBrush");
            eqPanel.Children.Add(bar);
        }

        _eqOverlay = new Border
        {
            Background = EqBgBrush,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(3, 2, 3, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 3, 3),
            Child = eqPanel,
            Visibility = Visibility.Collapsed
        };

        var tileGrid = new Grid { ClipToBounds = true };
        tileGrid.Children.Add(_dockFallbackGlyph);
        tileGrid.Children.Add(_dockArtImage);
        tileGrid.Children.Add(_eqOverlay);

        _dockTile = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(12),
            Background = TileBgBrush,
            BorderBrush = TileBorderBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = tileGrid
        };

        _eqTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(360)
        };
        _eqTimer.Tick += OnEqualizerTick;

        _popupProgressTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _popupProgressTimer.Tick += (_, _) => UpdatePopupProgressUi();

        _ = InitializeSessionManagerAsync();
    }

    public UIElement CreateDockVisual() => _dockTile;

    private async Task InitializeSessionManagerAsync()
    {
        try
        {
            _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed || _sessionManager is null) return;

            _sessionManager.CurrentSessionChanged += OnCurrentSessionChanged;
            AttachSession(_sessionManager.GetCurrentSession());
        }
        catch (Exception ex)
        {
            Logger.Warn($"Windows Media Session API unavailable: {ex.Message}");
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        if (_disposed) return;
        AttachSession(sender.GetCurrentSession());
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession is not null)
        {
            try
            {
                _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                _currentSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }
            catch
            {
                // Old session disposed.
            }
        }

        _currentSession = session;

        if (_currentSession is null)
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                _trackTitle = "Not Playing";
                _trackArtist = "Open Spotify, YouTube, or VLC";
                _sourceApp = string.Empty;
                _isPlaying = false;
                _currentArt = null;
                _currentBlurredArt = null;
                _position = TimeSpan.Zero;
                _duration = TimeSpan.Zero;
                SyncAllUi();
            });
            return;
        }

        _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
        _currentSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
        _currentSession.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        _ = RefreshSessionAsync(_currentSession);
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        _ = RefreshSessionAsync(sender);

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        _ = RefreshPlaybackStateAsync(sender);

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) =>
        RefreshTimelineState(sender);

    private async Task RefreshSessionAsync(GlobalSystemMediaTransportControlsSession session)
    {
        if (_disposed) return;

        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            string title = string.IsNullOrWhiteSpace(props?.Title) ? "Unknown Track" : props.Title.Trim();
            string artist = string.IsNullOrWhiteSpace(props?.Artist) ? "Unknown Artist" : props.Artist.Trim();
            string source = FormatSourceName(session.SourceAppUserModelId);
            bool playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            BitmapImage? art = null;
            string artKey = $"{title}|{artist}";

            if (_albumArtCache.TryGetValue(artKey, out var cached))
            {
                art = cached;
            }
            else if (props?.Thumbnail is not null)
            {
                art = await LoadFrozenAlbumArtAsync(props.Thumbnail);
                if (art is not null)
                {
                    if (_albumArtCache.Count > 24) _albumArtCache.Clear();
                    _albumArtCache[artKey] = art;
                }
            }

            if (_disposed) return;

            _ = _dispatcher.BeginInvoke(() =>
            {
                _trackTitle = title;
                _trackArtist = artist;
                _sourceApp = source;
                _isPlaying = playing;
                _currentArtKey = artKey;
                _currentArt = art;
                _currentBlurredArt = (_isPopupOpen && art is not null) ? GetOrRenderBlurredBackdrop(artKey, art) : null;
                _position = timeline?.Position ?? TimeSpan.Zero;
                _duration = timeline?.EndTime ?? TimeSpan.Zero;
                _lastTimelineUpdateUtc = timeline?.LastUpdatedTime is { } stamp && stamp > DateTimeOffset.MinValue
                    ? stamp : DateTimeOffset.UtcNow;
                SyncAllUi();
            });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not read media session properties: {ex.Message}");
        }
    }

    /// <summary>
    /// Renders a heavily blurred copy of the album art ONCE per track and freezes it
    /// so the Media popup's GlassPanel gets a rich song-colored wash at 0% idle CPU.
    /// </summary>
    private ImageSource? GetOrRenderBlurredBackdrop(string key, BitmapImage source)
    {
        if (_blurredBackdropCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        try
        {
            const int size = 128;
            var img = new Image
            {
                Source = source,
                Width = size,
                Height = size,
                Stretch = Stretch.UniformToFill,
                Effect = new BlurEffect { Radius = 36, RenderingBias = RenderingBias.Performance }
            };
            img.Measure(new Size(size, size));
            img.Arrange(new Rect(0, 0, size, size));

            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(img);
            rtb.Freeze();

            if (_blurredBackdropCache.Count > 16) _blurredBackdropCache.Clear();
            _blurredBackdropCache[key] = rtb;
            return rtb;
        }
        catch
        {
            return null;
        }
    }

    private Task RefreshPlaybackStateAsync(GlobalSystemMediaTransportControlsSession session)
    {
        if (_disposed) return Task.CompletedTask;
        try
        {
            var playback = session.GetPlaybackInfo();
            bool playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            _ = _dispatcher.BeginInvoke(() =>
            {
                _isPlaying = playing;
                SyncAllUi();
            });
        }
        catch
        {
            // Ignore transient errors.
        }
        return Task.CompletedTask;
    }

    private void RefreshTimelineState(GlobalSystemMediaTransportControlsSession session)
    {
        if (_disposed) return;
        try
        {
            var timeline = session.GetTimelineProperties();
            if (timeline is null) return;
            _ = _dispatcher.BeginInvoke(() =>
            {
                _position = timeline.Position;
                _duration = timeline.EndTime;
                _lastTimelineUpdateUtc = timeline?.LastUpdatedTime is { } stamp && stamp > DateTimeOffset.MinValue
                    ? stamp : DateTimeOffset.UtcNow;
                if (_isPopupOpen) UpdatePopupProgressUi();
            });
        }
        catch
        {
            // Ignore.
        }
    }

    private static async Task<BitmapImage?> LoadFrozenAlbumArtAsync(Windows.Storage.Streams.IRandomAccessStreamReference thumbRef)
    {
        try
        {
            using var winrtStream = await thumbRef.OpenReadAsync();
            using var netStream = winrtStream.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms).ConfigureAwait(false);
            ms.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 144;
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

    private void SyncAllUi()
    {
        if (_disposed) return;

        if (_currentArt is not null)
        {
            _dockArtImage.Source = _currentArt;
            _dockArtImage.Visibility = Visibility.Visible;
            _dockFallbackGlyph.Visibility = Visibility.Collapsed;
        }
        else
        {
            _dockArtImage.Source = null;
            _dockArtImage.Visibility = Visibility.Collapsed;
            _dockFallbackGlyph.Visibility = Visibility.Visible;
        }

        SetEqualizerRunning(_isPlaying);

        GlanceText = _isPlaying
            ? $"{_trackTitle} — {_trackArtist}"
            : (_trackTitle == "Not Playing" ? "Media" : $"{_trackTitle} (Paused)");

        Updated?.Invoke(this, EventArgs.Empty);

        if (_isPopupOpen)
        {
            UpdatePopupDetailsUi();
            UpdatePopupProgressUi();
            UpdatePopupTimerState();
        }
    }

    private void SetEqualizerRunning(bool playing)
    {
        bool animate = playing && GlassWindowHelper.AreAnimationsEnabled();
        _eqOverlay.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;

        if (animate == _eqAnimating) return;
        _eqAnimating = animate;

        if (animate)
        {
            _eqTimer.Start();
        }
        else
        {
            _eqTimer.Stop();
            for (int i = 0; i < _eqBars.Length; i++)
            {
                _eqBars[i].ScaleY = playing ? 0.65 : 0.35;
            }
        }
    }

    private void OnEqualizerTick(object? sender, EventArgs e)
    {
        if (_disposed || !_eqAnimating) return;
        _eqPhase = (_eqPhase + 1) % 6;
        double[,] pattern =
        {
            { 0.35, 0.90, 0.55 },
            { 0.85, 0.50, 0.95 },
            { 0.55, 1.00, 0.40 },
            { 0.95, 0.35, 0.80 },
            { 0.45, 0.75, 0.95 },
            { 0.75, 0.45, 0.35 }
        };

        for (int i = 0; i < 3; i++)
        {
            _eqBars[i].ScaleY = pattern[_eqPhase, i];
        }
    }

    public UIElement CreatePopup()
    {
        var root = new StackPanel { Width = 288 }; // 288 + 32 padding = 320px popup

        // Album art and track metadata
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _popupArtImage = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(_popupArtImage, BitmapScalingMode.HighQuality);

        _popupFallbackGlyph = new TextBlock
        {
            Text = "\uEC4F",
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 28,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _popupFallbackGlyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        var artClipHost = new Grid();
        artClipHost.Children.Add(_popupFallbackGlyph);
        artClipHost.Children.Add(_popupArtImage);
        artClipHost.Clip = new RectangleGeometry(new Rect(0, 0, 56, 56), 11, 11);

        var artBorder = new Border
        {
            Width = 58,
            Height = 58,
            CornerRadius = new CornerRadius(12),
            Background = TileBgBrush,
            BorderBrush = TileBorderBrush,
            BorderThickness = new Thickness(1),
            Child = artClipHost,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 16,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = 0.32,
                RenderingBias = RenderingBias.Performance
            }
        };
        Grid.SetColumn(artBorder, 0);
        topGrid.Children.Add(artBorder);

        var infoStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        };

        _popupTitleText = new TextBlock
        {
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _popupTitleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        _popupArtistText = new TextBlock
        {
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        };
        _popupArtistText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        _popupSourceText = new TextBlock
        {
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        };
        _popupSourceText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        infoStack.Children.Add(_popupTitleText);
        infoStack.Children.Add(_popupArtistText);
        infoStack.Children.Add(_popupSourceText);

        Grid.SetColumn(infoStack, 1);
        topGrid.Children.Add(infoStack);
        root.Children.Add(topGrid);

        // Interactive 4px progress bar that smoothly thickens to 8px on hover
        _progressFillBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0,
            CornerRadius = new CornerRadius(4)
        };
        _progressFillBorder.SetResourceReference(Border.BackgroundProperty, "AccentBrush");

        _progressTrackBorder = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = _progressFillBorder
        };
        _progressTrackBorder.SetResourceReference(Border.BackgroundProperty, "GlassTrackBrush");

        _timeline = new Grid
        {
            Height = 14,
            Margin = new Thickness(0, 6, 0, 1),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _progressTrackBorder }
        };
        _timeline.MouseEnter += (_, _) => AnimateProgressThickness(8);
        _timeline.MouseLeave += (_, _) => AnimateProgressThickness(4);
        root.Children.Add(_timeline);

        _transportRow = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        _popupElapsedText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        _popupDurationText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        foreach (var label in new[] { _popupElapsedText, _popupDurationText })
        {
            label.SetResourceReference(FrameworkElement.StyleProperty, "GlassCaptionTextStyle");
            _transportRow.Children.Add(label);
        }

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var prevBtn = CreateGlyphCircleButton("\uE892", 36, 15, "Previous track", isAccent: false);
        prevBtn.Click += async (_, _) => await SafeSessionCallAsync(s => s.TrySkipPreviousAsync().AsTask());

        _popupPlayPauseGlyph = new TextBlock
        {
            Text = "\uE768",
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
            FontSize = 20,
            Foreground = Brushes.White
        };

        var playBtn = new Button
        {
            Width = 42,
            Height = 42,
            Margin = new Thickness(10, 0, 10, 0),
            Content = _popupPlayPauseGlyph,
            BorderThickness = new Thickness(1)
        };
        System.Windows.Automation.AutomationProperties.SetName(playBtn, "Play or Pause");
        playBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
        playBtn.SetResourceReference(Button.BackgroundProperty, "AccentBrush");
        playBtn.Click += async (_, _) => await SafeSessionCallAsync(s => s.TryTogglePlayPauseAsync().AsTask());

        var nextBtn = CreateGlyphCircleButton("\uE893", 36, 15, "Next track", isAccent: false);
        nextBtn.Click += async (_, _) => await SafeSessionCallAsync(s => s.TrySkipNextAsync().AsTask());

        controls.Children.Add(prevBtn);
        controls.Children.Add(playBtn);
        controls.Children.Add(nextBtn);
        _transportRow.Children.Add(controls);
        root.Children.Add(_transportRow);

        // Optional Spotify Web API (OAuth PKCE) button when configured
        if (!string.IsNullOrWhiteSpace(_config.Widgets.SpotifyClientId))
        {
            var spotifyBtn = new Button
            {
                Content = _spotifyAuth.IsAuthenticated ? "♥ Like on Spotify" : "Connect Spotify Web API",
                Margin = new Thickness(0, 12, 0, 0)
            };
            spotifyBtn.SetResourceReference(FrameworkElement.StyleProperty, "GlassSecondaryButtonStyle");
            spotifyBtn.Click += async (_, _) =>
            {
                if (!_spotifyAuth.IsAuthenticated)
                {
                    bool ok = await _spotifyAuth.SignInAsync(_config.Widgets.SpotifyClientId);
                    spotifyBtn.Content = ok ? "♥ Like on Spotify" : "Retry Spotify Login";
                }
                else
                {
                    bool liked = await _spotifyAuth.LikeCurrentTrackAsync();
                    spotifyBtn.Content = liked ? "✓ Saved to Liked Songs" : "♥ Like on Spotify";
                }
            };
            root.Children.Add(spotifyBtn);
        }

        UpdatePopupDetailsUi();
        UpdatePopupProgressUi();

        return root;
    }

    private void AnimateProgressThickness(double targetHeight)
    {
        if (_progressTrackBorder is null) return;
        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            _progressTrackBorder.Height = targetHeight;
            return;
        }

        _progressTrackBorder.BeginAnimation(
            FrameworkElement.HeightProperty,
            new DoubleAnimation(targetHeight, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
    }

    public void OnPopupOpened()
    {
        _isPopupOpen = true;
        if (_currentArt is not null && _currentBlurredArt is null)
        {
            _currentBlurredArt = GetOrRenderBlurredBackdrop(_currentArtKey, _currentArt);
            Updated?.Invoke(this, EventArgs.Empty);
        }
        UpdatePopupDetailsUi();
        UpdatePopupProgressUi();
        UpdatePopupTimerState();
    }

    public void OnPopupClosed()
    {
        _isPopupOpen = false;
        _popupProgressTimer.Stop();
        _popupArtImage = null;
        _popupFallbackGlyph = null;
        _popupTitleText = null;
        _popupArtistText = null;
        _popupSourceText = null;
        _popupPlayPauseGlyph = null;
        _transportRow = null;
        _timeline = null;
        _progressTrackBorder = null;
        _progressFillBorder = null;
        _popupElapsedText = null;
        _popupDurationText = null;
    }

    private void UpdatePopupTimerState()
    {
        if (_isPopupOpen && _isPlaying) _popupProgressTimer.Start();
        else _popupProgressTimer.Stop();
    }

    private void UpdatePopupDetailsUi()
    {
        if (_popupTitleText is null || _popupArtistText is null || _popupSourceText is null) return;

        _popupArtistText.Visibility = string.IsNullOrWhiteSpace(_trackArtist) ? Visibility.Collapsed : Visibility.Visible;
        _popupTitleText.Text = _trackTitle;
        _popupArtistText.Text = _trackArtist;
        _popupSourceText.Text = string.IsNullOrWhiteSpace(_sourceApp) ? "Windows Media" : _sourceApp;

        if (_popupPlayPauseGlyph is not null)
        {
            _popupPlayPauseGlyph.Text = _isPlaying ? "\uE769" : "\uE768"; // Pause vs Play
        }

        if (_popupArtImage is not null && _popupFallbackGlyph is not null)
        {
            _popupArtImage.Source = _currentArt;
            _popupArtImage.Visibility = _currentArt is not null ? Visibility.Visible : Visibility.Collapsed;
            _popupFallbackGlyph.Visibility = _currentArt is not null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    internal void UpdatePlaybackLayout(bool active, TimeSpan duration)
    {
        if (_transportRow is null || _timeline is null || _popupElapsedText is null ||
            _popupDurationText is null || _popupSourceText is null) return;
        _popupSourceText.Visibility = _transportRow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        _timeline.Visibility = _popupElapsedText.Visibility = _popupDurationText.Visibility =
            active && duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePopupProgressUi()
    {
        if (_progressFillBorder is null || _popupElapsedText is null || _popupDurationText is null) return;

        UpdatePlaybackLayout(_currentSession is not null, _duration);
        TimeSpan effectivePos = _position;
        if (_isPlaying && _lastTimelineUpdateUtc > DateTimeOffset.MinValue)
        {
            var delta = DateTimeOffset.UtcNow - _lastTimelineUpdateUtc;
            if (delta > TimeSpan.Zero && delta < TimeSpan.FromHours(6)) effectivePos += delta;
        }

        if (_duration > TimeSpan.Zero)
        {
            if (effectivePos > _duration) effectivePos = _duration;
            _lastProgressRatio = Math.Clamp(effectivePos.TotalSeconds / _duration.TotalSeconds, 0, 1);
            _progressFillBorder.Width = 288.0 * _lastProgressRatio;
            _popupElapsedText.Text = FormatDuration(effectivePos);
            _popupDurationText.Text = FormatDuration(_duration);
        }
        else
        {
            _lastProgressRatio = 0;
            _progressFillBorder.Width = 0;
            _popupElapsedText.Text = "0:00";
            _popupDurationText.Text = "0:00";
        }
    }

    private async Task SafeSessionCallAsync(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
    {
        try
        {
            var session = _currentSession ?? _sessionManager?.GetCurrentSession();
            if (session is not null) await action(session);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Media control command failed: {ex.Message}");
        }
    }

    private static string FormatDuration(TimeSpan ts) =>
        ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";

    private static string FormatSourceName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return string.Empty;
        if (appId.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (appId.Contains("msedge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (appId.Contains("chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
        if (appId.Contains("firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
        if (appId.Contains("vlc", StringComparison.OrdinalIgnoreCase)) return "VLC";
        return System.IO.Path.GetFileNameWithoutExtension(appId);
    }

    private static Button CreateGlyphCircleButton(string glyph, double size, double fontSize, string name, bool isAccent)
    {
        var btn = new Button
        {
            Width = size,
            Height = size,
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFontFamily"],
                FontSize = fontSize
            }
        };
        System.Windows.Automation.AutomationProperties.SetName(btn, name);
        btn.SetResourceReference(FrameworkElement.StyleProperty, "GlassCircleButtonStyle");
        if (isAccent) btn.SetResourceReference(Button.BackgroundProperty, "AccentBrush");
        return btn;
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public void SetSuspended(bool suspended)
    {
        if (_disposed || _isSuspended == suspended) return;
        _isSuspended = suspended;
        if (suspended)
        {
            _eqTimer.Stop();
            _popupProgressTimer.Stop();
        }
        else
        {
            if (_eqAnimating && _isPlaying) _eqTimer.Start();
            if (_isPopupOpen && _isPlaying) _popupProgressTimer.Start();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _popupProgressTimer.Stop();
        _eqTimer.Stop();
        _eqTimer.Tick -= OnEqualizerTick;

        if (_sessionManager is not null) _sessionManager.CurrentSessionChanged -= OnCurrentSessionChanged;
        if (_currentSession is not null)
        {
            try
            {
                _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                _currentSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }
            catch
            {
                // Ignore.
            }
        }

        _spotifyAuth.Dispose();
        _albumArtCache.Clear();
        _blurredBackdropCache.Clear();
    }
}
