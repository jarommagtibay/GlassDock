using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassDock.Core;
using GlassDock.Models;
using Windows.Media.Control;

namespace GlassDock.Widgets.Media;

/// <summary>
/// Spotify & Media Controls widget powered by Windows GlobalSystemMediaTransportControlsSessionManager.
/// 100% event-driven when idle (zero polling); runs equalizer animation ONLY while actively playing,
/// and updates progress bar ONLY while popup is open & playing.
/// </summary>
public sealed class MediaWidget : IWidget
{
    private static readonly SolidColorBrush TileBgBrush = FreezeBrush(Color.FromArgb(0xD8, 0x1D, 0x26, 0x22));
    private static readonly SolidColorBrush TileBorderBrush = FreezeBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SpotifyGreenBrush = FreezeBrush(Color.FromRgb(0x1D, 0xB9, 0x54));
    private static readonly SolidColorBrush EqBgBrush = FreezeBrush(Color.FromArgb(0xB8, 0x0D, 0x10, 0x15));
    private static readonly SolidColorBrush ControlBgBrush = FreezeBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80));
    private static readonly SolidColorBrush TrackBgBrush = FreezeBrush(Color.FromArgb(0x38, 0x80, 0x80, 0x80));

    private readonly DockConfig _config;
    private readonly Dispatcher _dispatcher;
    private readonly SpotifyPkceAuthService _spotifyAuth = new();
    private readonly ConcurrentDictionary<string, BitmapImage> _albumArtCache = new(StringComparer.OrdinalIgnoreCase);

    // Dock tile visuals
    private readonly Border _dockTile;
    private readonly Image _dockArtImage;
    private readonly TextBlock _dockFallbackGlyph;
    private readonly Border _eqOverlay;
    private readonly ScaleTransform[] _eqBars = new ScaleTransform[3];
    private readonly DispatcherTimer _eqTimer;
    private int _eqPhase;
    private bool _eqAnimating;

    // GSMTC session state
    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private string _trackTitle = "Not Playing";
    private string _trackArtist = "Open Spotify, YouTube, or VLC";
    private string _sourceApp = string.Empty;
    private bool _isPlaying;
    private BitmapImage? _currentArt;
    private TimeSpan _position = TimeSpan.Zero;
    private TimeSpan _duration = TimeSpan.Zero;
    private DateTimeOffset _lastTimelineUpdateUtc = DateTimeOffset.UtcNow;

    // Popup live controls (updated only while open)
    private readonly DispatcherTimer _popupProgressTimer;
    private bool _isPopupOpen;
    private Image? _popupArtImage;
    private TextBlock? _popupFallbackGlyph;
    private TextBlock? _popupTitleText;
    private TextBlock? _popupArtistText;
    private TextBlock? _popupSourceText;
    private Button? _popupPlayPauseBtn;
    private ProgressBar? _popupProgressBar;
    private TextBlock? _popupElapsedText;
    private TextBlock? _popupDurationText;
    private bool _disposed;

    public string Id => "media";
    public string Title => "Now Playing";
    public ImageSource? Icon => _currentArt;
    public string GlanceText { get; private set; } = "Media";

    public event EventHandler? Updated;

    public MediaWidget(DockConfig config)
    {
        _config = config;
        _dispatcher = Application.Current.Dispatcher;

        // Build dock tile (album art + tiny equalizer badge when playing)
        _dockArtImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetBitmapScalingMode(_dockArtImage, BitmapScalingMode.HighQuality);

        _dockFallbackGlyph = new TextBlock
        {
            Text = "♫",
            FontSize = 22,
            Foreground = SpotifyGreenBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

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
                Fill = SpotifyGreenBrush,
                Margin = new Thickness(1, 0, 1, 0),
                RenderTransformOrigin = new Point(0.5, 1.0),
                RenderTransform = scale
            };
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

        var tileGrid = new Grid
        {
            ClipToBounds = true
        };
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

        // Ultra-low-overhead stepped equalizer timer (~3.8 fps, runs ONLY while actively playing)
        _eqTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(260)
        };
        _eqTimer.Tick += OnEqualizerTick;

        // Progress bar timer runs ONLY when popup is open AND playback is active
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

    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        CurrentSessionChangedEventArgs args)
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
                // Old session may already be disposed by Windows.
            }
        }

        _currentSession = session;

        if (_currentSession is null)
        {
            _dispatcher.BeginInvoke(() =>
            {
                _trackTitle = "Not Playing";
                _trackArtist = "Open Spotify, YouTube, or VLC";
                _sourceApp = string.Empty;
                _isPlaying = false;
                _currentArt = null;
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
                _currentArt = art;
                _position = timeline?.Position ?? TimeSpan.Zero;
                _duration = timeline?.EndTime ?? TimeSpan.Zero;
                _lastTimelineUpdateUtc = timeline?.LastUpdatedTime ?? DateTimeOffset.UtcNow;
                SyncAllUi();
            });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not read media session properties: {ex.Message}");
        }
    }

    private Task RefreshPlaybackStateAsync(GlobalSystemMediaTransportControlsSession session)
    {
        if (_disposed) return Task.CompletedTask;

        try
        {
            var playback = session.GetPlaybackInfo();
            bool playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            _dispatcher.BeginInvoke(() =>
            {
                _isPlaying = playing;
                SyncAllUi();
            });
        }
        catch
        {
            // Ignore transient session errors.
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

            _dispatcher.BeginInvoke(() =>
            {
                _position = timeline.Position;
                _duration = timeline.EndTime;
                _lastTimelineUpdateUtc = timeline.LastUpdatedTime;
                if (_isPopupOpen) UpdatePopupProgressUi();
            });
        }
        catch
        {
            // Ignore transient session errors.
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

        // Update dock tile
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

        // Update popup if open
        if (_isPopupOpen)
        {
            UpdatePopupDetailsUi();
            UpdatePopupTimerState();
        }
    }

    private void SetEqualizerRunning(bool playing)
    {
        _eqOverlay.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;

        if (playing == _eqAnimating) return;
        _eqAnimating = playing;

        if (playing)
        {
            _eqTimer.Start();
        }
        else
        {
            _eqTimer.Stop();
            for (int i = 0; i < _eqBars.Length; i++)
            {
                _eqBars[i].ScaleY = 0.35;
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
        var root = new StackPanel { Width = 304 };

        // Top row: album art + track info
        var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _popupArtImage = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(_popupArtImage, BitmapScalingMode.HighQuality);

        _popupFallbackGlyph = new TextBlock
        {
            Text = "♫",
            FontSize = 28,
            Foreground = SpotifyGreenBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var artHost = new Grid();
        artHost.Children.Add(_popupFallbackGlyph);
        artHost.Children.Add(_popupArtImage);

        var artBorder = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(12),
            Background = TileBgBrush,
            BorderBrush = TileBorderBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = artHost
        };
        Grid.SetColumn(artBorder, 0);
        topGrid.Children.Add(artBorder);

        var infoStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };

        _popupTitleText = new TextBlock
        {
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _popupTitleText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        _popupArtistText = new TextBlock
        {
            FontSize = 12.5,
            Opacity = 0.78,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        };
        _popupArtistText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        _popupSourceText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.55,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _popupSourceText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        infoStack.Children.Add(_popupTitleText);
        infoStack.Children.Add(_popupArtistText);
        infoStack.Children.Add(_popupSourceText);

        Grid.SetColumn(infoStack, 1);
        topGrid.Children.Add(infoStack);
        root.Children.Add(topGrid);

        // Progress bar + timestamps
        _popupProgressBar = new ProgressBar
        {
            Height = 5,
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Foreground = SpotifyGreenBrush,
            Background = TrackBgBrush,
            BorderThickness = new Thickness(0)
        };
        root.Children.Add(_popupProgressBar);

        var timeGrid = new Grid { Margin = new Thickness(0, 4, 0, 10) };
        timeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        timeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _popupElapsedText = new TextBlock { FontSize = 10.5, Opacity = 0.65, Text = "0:00" };
        _popupElapsedText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        _popupDurationText = new TextBlock { FontSize = 10.5, Opacity = 0.65, Text = "0:00" };
        _popupDurationText.SetResourceReference(TextBlock.ForegroundProperty, "TooltipForegroundBrush");

        Grid.SetColumn(_popupElapsedText, 0);
        Grid.SetColumn(_popupDurationText, 1);
        timeGrid.Children.Add(_popupElapsedText);
        timeGrid.Children.Add(_popupDurationText);
        root.Children.Add(timeGrid);

        // Transport controls (Prev / Play-Pause / Next)
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var prevBtn = CreateTransportButton("⏮", 36, 36);
        prevBtn.Click += async (_, _) => await SafeSessionCallAsync(s => s.TrySkipPreviousAsync().AsTask());

        _popupPlayPauseBtn = CreateTransportButton("▶", 44, 44);
        _popupPlayPauseBtn.Margin = new Thickness(14, 0, 14, 0);
        _popupPlayPauseBtn.Background = SpotifyGreenBrush;
        _popupPlayPauseBtn.Foreground = Brushes.White;
        _popupPlayPauseBtn.Click += async (_, _) => await SafeSessionCallAsync(s => s.TryTogglePlayPauseAsync().AsTask());

        var nextBtn = CreateTransportButton("⏭", 36, 36);
        nextBtn.Click += async (_, _) => await SafeSessionCallAsync(s => s.TrySkipNextAsync().AsTask());

        controls.Children.Add(prevBtn);
        controls.Children.Add(_popupPlayPauseBtn);
        controls.Children.Add(nextBtn);
        root.Children.Add(controls);

        // Optional Spotify Web API (PKCE) quick action when user configures a Client ID in Settings
        if (!string.IsNullOrWhiteSpace(_config.Widgets.SpotifyClientId))
        {
            var spotifyBtn = new Button
            {
                Content = _spotifyAuth.IsAuthenticated ? "♥ Like on Spotify" : "Connect Spotify Web API",
                Margin = new Thickness(0, 12, 0, 0),
                Padding = new Thickness(12, 6, 12, 6),
                Background = ControlBgBrush,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            spotifyBtn.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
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

    public void OnPopupOpened()
    {
        _isPopupOpen = true;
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
        _popupPlayPauseBtn = null;
        _popupProgressBar = null;
        _popupElapsedText = null;
        _popupDurationText = null;
    }

    private void UpdatePopupTimerState()
    {
        if (_isPopupOpen && _isPlaying)
        {
            _popupProgressTimer.Start();
        }
        else
        {
            _popupProgressTimer.Stop();
        }
    }

    private void UpdatePopupDetailsUi()
    {
        if (_popupTitleText is null || _popupArtistText is null || _popupSourceText is null) return;

        _popupTitleText.Text = _trackTitle;
        _popupArtistText.Text = _trackArtist;
        _popupSourceText.Text = string.IsNullOrWhiteSpace(_sourceApp) ? "Windows Media" : _sourceApp;

        if (_popupPlayPauseBtn is not null)
        {
            _popupPlayPauseBtn.Content = _isPlaying ? "⏸" : "▶";
        }

        if (_popupArtImage is not null && _popupFallbackGlyph is not null)
        {
            _popupArtImage.Source = _currentArt;
            _popupArtImage.Visibility = _currentArt is not null ? Visibility.Visible : Visibility.Collapsed;
            _popupFallbackGlyph.Visibility = _currentArt is not null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void UpdatePopupProgressUi()
    {
        if (_popupProgressBar is null || _popupElapsedText is null || _popupDurationText is null) return;

        TimeSpan effectivePos = _position;
        if (_isPlaying && _lastTimelineUpdateUtc > DateTimeOffset.MinValue)
        {
            var delta = DateTimeOffset.UtcNow - _lastTimelineUpdateUtc;
            if (delta > TimeSpan.Zero && delta < TimeSpan.FromHours(6))
            {
                effectivePos += delta;
            }
        }

        if (_duration > TimeSpan.Zero)
        {
            if (effectivePos > _duration) effectivePos = _duration;
            _popupProgressBar.Value = Math.Clamp((effectivePos.TotalSeconds / _duration.TotalSeconds) * 100.0, 0, 100);
            _popupElapsedText.Text = FormatDuration(effectivePos);
            _popupDurationText.Text = FormatDuration(_duration);
        }
        else
        {
            _popupProgressBar.Value = 0;
            _popupElapsedText.Text = "0:00";
            _popupDurationText.Text = "0:00";
        }
    }

    private async Task SafeSessionCallAsync(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
    {
        try
        {
            var session = _currentSession ?? _sessionManager?.GetCurrentSession();
            if (session is not null)
            {
                await action(session);
            }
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

    private static Button CreateTransportButton(string label, double width, double height)
    {
        var btn = new Button
        {
            Content = label,
            Width = width,
            Height = height,
            FontSize = 15,
            Background = ControlBgBrush,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        btn.SetResourceReference(Button.ForegroundProperty, "TooltipForegroundBrush");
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

        _popupProgressTimer.Stop();
        _eqTimer.Stop();
        _eqTimer.Tick -= OnEqualizerTick;
        SetEqualizerRunning(false);

        if (_sessionManager is not null)
        {
            _sessionManager.CurrentSessionChanged -= OnCurrentSessionChanged;
        }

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
    }
}
