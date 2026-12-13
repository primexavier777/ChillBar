using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WinIslandNative.Models;
using ProgressBarStyle = WinIslandNative.Models.ProgressBarStyle;
using WinIslandNative.Services;

namespace WinIslandNative;

public partial class MainWindow : Window
{
    private const double IdleSize = 40.0;
    private const double TuckWidth = 16.0;
    private const double TuckHeight = 54.0;
    private const double PillWidth = 164.0;
    private const double PillHeight = 40.0;
    private const double ExpandedWidth = 360.0;
    private const double ExpandedHeight = 200.0;
    private const double SettingsWidth = 380.0;
    private const double SettingsHeight = 310.0;

    private readonly AppConfig _config;
    private readonly MediaService _mediaService = new();
    private readonly LyricsService _lyricsService = new();
    private readonly SpringAnimator _spring = new();
    private readonly TrayService _trayService;
    private IntPtr _hwnd;
    private string _settingsTab = "connections"; // connections | theme | dock
    private bool _initializingUi = true;

    private readonly DispatcherTimer _waveTimer;
    private readonly DispatcherTimer _timelineTimer;
    private readonly DispatcherTimer _lingerTimer;
    private readonly DispatcherTimer _volumeHudTimer;
    private readonly DispatcherTimer _fullscreenTimer;

    private bool _isExpanded;
    private bool _isHovered;
    private bool _shouldShowMedia;
    private bool _isSeeking;
    private bool _showLyrics;
    private bool _hiddenByFullscreen;
    private LyricsResult? _currentLyrics;
    private string _lyricsTrackKey = string.Empty;
    private double _displayPosition;
    private string _lastTrackKey = string.Empty;
    private string _currentMode = "music"; // music | calendar | settings

    // Drag & magnetic snap state
    private bool _isMouseDown;
    private bool _isDragging;
    private System.Windows.Point _dragStartScreen;
    private double _dragStartWinLeft;
    private double _dragStartWinTop;

    // Calendar state
    private DateTime _calMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _calSelected = DateTime.Today;

    private readonly Random _rng = new();
    private double _waveTick;

    public MainWindow()
    {
        InitializeComponent();

        Width = DockManager.HostWidth;
        Height = DockManager.HostHeight;

        _config = ConfigService.Load();
        _mediaService.SetSourcePreferences(_config.PreferredSource, _config.LockedSourceAppId);

        _trayService = new TrayService(_config);
        _trayService.DockSelected += SetDockPosition;
        _trayService.DisplayModeSelected += SetDisplayMode;
        _trayService.SourceSelected += src => SetPreferredSource(src, string.Empty);
        _trayService.OpenSetupWindowRequested += () => Dispatcher.Invoke(OpenSettingsInIsland);
        _trayService.LaunchSpotifyRequested += () => MediaService.LaunchSpotify();
        _trayService.ToggleExpandRequested += () => Dispatcher.Invoke(ToggleExpand);
        _trayService.ToggleTuckRequested += () => Dispatcher.Invoke(ToggleEdgeTuck);
        _trayService.StartupToggled += enabled =>
        {
            StartupService.SetEnabled(enabled);
            _config.RunAtStartup = enabled;
            ConfigService.Save(_config);
            Dispatcher.Invoke(SyncSettingsUi);
        };
        _trayService.ExitRequested += () => Dispatcher.Invoke(Close);

        _spring.FrameUpdated += OnSpringFrame;

        _waveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(95) };
        _waveTimer.Tick += OnWaveTick;

        // 250ms timeline tick for smooth wave & synced lyrics
        _timelineTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timelineTimer.Tick += OnTimelineTick;

        _volumeHudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _volumeHudTimer.Tick += (_, _) =>
        {
            _volumeHudTimer.Stop();
            VolumeHudToast.Visibility = Visibility.Collapsed;
        };

        _fullscreenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _fullscreenTimer.Tick += OnFullscreenCheckTick;
        _fullscreenTimer.Start();

        _lingerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _lingerTimer.Tick += (_, _) =>
        {
            _lingerTimer.Stop();
            if (!_mediaService.Current.IsPlaying)
            {
                _shouldShowMedia = false;
                UpdateIslandLayout(animate: true);
            }
        };

        _mediaService.MediaUpdated += snap => Dispatcher.BeginInvoke(() => ApplyMediaSnapshot(snap));

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Deactivated += (_, _) =>
        {
            if (_isExpanded && !_isDragging)
                SetExpanded(false);
        };
        Closed += OnWindowClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
        FullscreenService.SetCapturePrivacy(_hwnd, _config.HideFromCapture);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyHostWindowAnchor();
        ApplyBackgroundTheme();
        SyncSettingsUi();
        _initializingUi = false;
        RenderCalendar();
        _spring.SnapTo(IdleSize, IdleSize, 20.0);

        await _mediaService.InitializeAsync();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _spring.Stop();
        _waveTimer.Stop();
        _timelineTimer.Stop();
        _lingerTimer.Stop();
        _volumeHudTimer.Stop();
        _fullscreenTimer.Stop();
        _mediaService.Dispose();
        _trayService.Dispose();
    }

    // =========================================================================
    // FIXED-HOST ANCHORING (ZERO JUMPING / ZERO TELEPORTING / ZERO CLIPPING)
    // =========================================================================

    private void ApplyHostWindowAnchor()
    {
        var area = DockManager.GetWorkAreaDip(this, _config.MonitorIndex);
        var hostTopLeft = DockManager.ComputeHostWindowTopLeft(area, _config.DockPosition, _config.CustomX, _config.CustomY);

        Width = DockManager.HostWidth;
        Height = DockManager.HostHeight;
        Left = hostTopLeft.X;
        Top = hostTopLeft.Y;

        var (hAlign, vAlign, margin) = DockManager.GetIslandAlignment(_config.DockPosition, _config.DisplayMode);
        IslandBorder.HorizontalAlignment = hAlign;
        IslandBorder.VerticalAlignment = vAlign;
        IslandBorder.Margin = margin;
    }

    private (double w, double h, double r) GetTargetDimensions()
    {
        if (_isExpanded)
        {
            if (_currentMode == "settings") return (SettingsWidth, SettingsHeight, 26.0);
            return (ExpandedWidth, ExpandedHeight, 28.0);
        }
        if (_config.IsEdgeTucked && !_isHovered) return (TuckWidth, TuckHeight, 8.0);
        if (_shouldShowMedia) return (PillWidth, PillHeight, 20.0);
        return (IdleSize, IdleSize, 20.0);
    }

    private void UpdateIslandLayout(bool animate)
    {
        var (w, h, r) = GetTargetDimensions();

        bool tuckedVisual = !_isExpanded && _config.IsEdgeTucked && !_isHovered;
        EdgeTuckedView.Visibility = tuckedVisual ? Visibility.Visible : Visibility.Collapsed;
        CollapsedIdleView.Visibility = (!tuckedVisual && !_isExpanded && !_shouldShowMedia) ? Visibility.Visible : Visibility.Collapsed;
        CollapsedMediaView.Visibility = (!tuckedVisual && !_isExpanded && _shouldShowMedia) ? Visibility.Visible : Visibility.Collapsed;
        ExpandedView.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;

        UpdateWaveTimerState();

        if (animate)
            _spring.AnimateTo(w, h, r);
        else
            _spring.SnapTo(w, h, r);
    }

    /// <summary>
    /// Animates ONLY IslandBorder inside the fixed host Window — OS window never moves or resizes!
    /// </summary>
    private void OnSpringFrame(double w, double h, double r)
    {
        double clampedW = Math.Max(36, w);
        double clampedH = Math.Max(36, h);
        double clampedR = Math.Max(0, r);

        IslandBorder.Width = clampedW;
        IslandBorder.Height = clampedH;
        IslandBorder.CornerRadius = DockManager.ComputeCornerRadius(_config.DockPosition, _config.DisplayMode, clampedR);

        // Clip inner blurred background cleanly to the rounded border
        double innerW = Math.Max(1, clampedW - 2);
        double innerH = Math.Max(1, clampedH - 2);
        double clipR = _config.DisplayMode == DisplayMode.Attached ? Math.Min(clampedR, 18) : clampedR;
        IslandClipHost.Clip = new RectangleGeometry(new Rect(0, 0, innerW, innerH), clipR, clipR);
    }

    // =========================================================================
    // BACKGROUND THEMES (BLURRED ART / GRADIENT / FROSTED GLASS / PURE BLACK)
    // =========================================================================

    private void ApplyBackgroundTheme()
    {
        var snap = _mediaService.Current;
        var accent = snap.AccentColor;
        double opacity = Math.Clamp(_config.BackgroundOpacity, 0.55, 1.0);
        byte alpha = (byte)Math.Round(opacity * 255);

        BgBlurredArtImage.Visibility = Visibility.Collapsed;
        BgGradientOverlay.Visibility = Visibility.Collapsed;

        switch (_config.BackgroundTheme)
        {
            case BackgroundTheme.BlurredArt:
                IslandBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 10, 11, 16));
                if (snap.Artwork != null && snap.HasSession)
                {
                    BgBlurredArtImage.Source = snap.Artwork;
                    BgBlurredArtImage.Visibility = Visibility.Visible;
                    BgScrimOverlay.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)Math.Round(opacity * 155), 4, 5, 10));
                }
                else
                {
                    BgScrimOverlay.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 10, 11, 16));
                }
                break;

            case BackgroundTheme.DynamicGradient:
                IslandBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 10, 11, 16));
                var c1 = (snap.HasSession && accent != Colors.White)
                    ? System.Windows.Media.Color.FromArgb((byte)Math.Round(opacity * 195), (byte)(accent.R * 0.45), (byte)(accent.G * 0.45), (byte)(accent.B * 0.45))
                    : System.Windows.Media.Color.FromArgb(alpha, 24, 28, 44);
                var c2 = System.Windows.Media.Color.FromArgb(alpha, 8, 9, 14);
                BgGradientOverlay.Background = new LinearGradientBrush(c1, c2, new System.Windows.Point(0, 0), new System.Windows.Point(1, 1));
                BgGradientOverlay.Visibility = Visibility.Visible;
                BgScrimOverlay.Background = System.Windows.Media.Brushes.Transparent;
                break;

            case BackgroundTheme.FrostedGlass:
                IslandBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)Math.Round(opacity * 205), 18, 20, 28));
                BgScrimOverlay.Background = new LinearGradientBrush(
                    System.Windows.Media.Color.FromArgb(30, 255, 255, 255),
                    System.Windows.Media.Color.FromArgb(0, 255, 255, 255),
                    new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));
                break;

            case BackgroundTheme.PureBlack:
            default:
                IslandBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 0, 0, 0));
                BgScrimOverlay.Background = System.Windows.Media.Brushes.Transparent;
                break;
        }
    }

    // =========================================================================
    // MEDIA SYNC & COLOR GLOW
    // =========================================================================

    private void ApplyMediaSnapshot(MediaSnapshot snap)
    {
        if (snap.IsPlaying)
        {
            _shouldShowMedia = true;
            _lingerTimer.Stop();
            if (!_timelineTimer.IsEnabled) _timelineTimer.Start();
        }
        else if (snap.HasSession && _shouldShowMedia)
        {
            _timelineTimer.Stop();
            if (!_lingerTimer.IsEnabled) _lingerTimer.Start();
        }
        else if (!snap.HasSession)
        {
            _timelineTimer.Stop();
            _lingerTimer.Stop();
            _shouldShowMedia = false;
        }

        if (!_isSeeking)
        {
            if (snap.TrackKey != _lastTrackKey)
            {
                _lastTrackKey = snap.TrackKey;
                _displayPosition = snap.PositionSeconds;
            }
            else if (!snap.IsPlaying || snap.PositionSeconds > _displayPosition || Math.Abs(snap.PositionSeconds - _displayPosition) > 3.0)
            {
                _displayPosition = snap.PositionSeconds;
            }
        }

        CollapsedTitleText.Text = string.IsNullOrWhiteSpace(snap.Title) ? "Bilinmeyen Parça" : snap.Title;
        CollapsedArtistText.Text = string.IsNullOrWhiteSpace(snap.Artist) ? "Bilinmeyen Sanatçı" : snap.Artist;

        if (snap.Artwork != null)
        {
            CollapsedArtBrush.ImageSource = snap.Artwork;
            CollapsedArtEllipse.Visibility = Visibility.Visible;
            CollapsedMusicPlaceholder.Visibility = Visibility.Collapsed;

            ExpandedArtImage.Source = snap.Artwork;
            ExpandedArtImage.Visibility = Visibility.Visible;
            ExpandedArtPlaceholder.Visibility = Visibility.Collapsed;
        }
        else
        {
            CollapsedArtEllipse.Visibility = Visibility.Collapsed;
            CollapsedMusicPlaceholder.Visibility = Visibility.Visible;

            ExpandedArtImage.Source = null;
            ExpandedArtImage.Visibility = Visibility.Collapsed;
            ExpandedArtPlaceholder.Visibility = Visibility.Visible;
        }

        var accent = snap.AccentColor;
        var accentBrush = new SolidColorBrush(accent);
        WaveBar1.Background = accentBrush;
        WaveBar2.Background = accentBrush;
        WaveBar3.Background = accentBrush;
        WaveBar4.Background = accentBrush;
        WaveBar5.Background = accentBrush;
        SeekTrackFill.Background = accentBrush;
        SeekWavePath.Stroke = accentBrush;
        EdgeTuckAccentBar.Background = accentBrush;
        ExpandedArtGlow.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, accent.R, accent.G, accent.B));
        ExpandedArtGlow.Visibility = snap.IsPlaying ? Visibility.Visible : Visibility.Collapsed;

        IslandGlow.Color = (snap.IsPlaying && accent != Colors.White) ? accent : Colors.Black;
        IslandGlow.Opacity = (snap.IsPlaying && accent != Colors.White) ? 0.55 : 0.65;

        MusicEmptyPanel.Visibility = snap.HasSession ? Visibility.Collapsed : Visibility.Visible;
        MusicActiveContent.Visibility = snap.HasSession ? Visibility.Visible : Visibility.Collapsed;
        MusicEmptyTitleText.Text = _config.PreferredSource == PreferredSource.Spotify
            ? "Spotify'da çalan şarkı yok"
            : (_config.PreferredSource == PreferredSource.YouTube ? "YouTube / Tarayıcıda medya yok" : "Şu an çalan medya yok");

        ExpandedTitleText.Text = snap.Title;
        ExpandedArtistText.Text = snap.Artist;
        ExpandedSourceText.Text = MediaService.GetFriendlySourceName(snap.SourceAppId);
        ExpandedSourceDot.Fill = new SolidColorBrush(snap.IsSpotify
            ? System.Windows.Media.Color.FromRgb(29, 185, 84)
            : System.Windows.Media.Color.FromRgb(255, 77, 77));

        // Show 1-click source switcher whenever 2+ media apps (e.g. Spotify + YouTube) are open
        QuickSwitchSourceBtn.Visibility = (snap.ActiveSessions.Count >= 2) ? Visibility.Visible : Visibility.Collapsed;

        PlayPauseIcon.Data = Geometry.Parse(snap.IsPlaying
            ? "M6 19h4V5H6v14zm8-14v14h4V5h-4z"
            : "M8 5v14l11-7z");

        ApplyBackgroundTheme();
        UpdateCollapsedHoverVisuals();
        UpdateSeekbarVisuals();
        RenderInIslandSessions(snap);
        if (_showLyrics && snap.HasSession && snap.TrackKey != _lyricsTrackKey)
            _ = LoadLyricsForCurrentTrackAsync();
        UpdateSyncedLyricsDisplay();
        UpdateIslandLayout(animate: true);
    }

    private void UpdateCollapsedHoverVisuals()
    {
        bool playing = _mediaService.Current.IsPlaying;
        if (_isHovered && !_isExpanded)
        {
            CollapsedHoverInfo.Visibility = Visibility.Visible;
            CollapsedWavePanel.Visibility = Visibility.Collapsed;
            CollapsedPausedDot.Visibility = Visibility.Collapsed;
        }
        else
        {
            CollapsedHoverInfo.Visibility = Visibility.Collapsed;
            CollapsedWavePanel.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;
            CollapsedPausedDot.Visibility = playing ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void UpdateWaveTimerState()
    {
        bool shouldAnimateWave = !_isExpanded && _shouldShowMedia && _mediaService.Current.IsPlaying && !_isHovered;
        if (shouldAnimateWave && !_waveTimer.IsEnabled)
            _waveTimer.Start();
        else if (!shouldAnimateWave && _waveTimer.IsEnabled)
            _waveTimer.Stop();
    }

    private void OnWaveTick(object? sender, EventArgs e)
    {
        _waveTick += 0.55;
        WaveBar1.Height = 4 + 12 * (0.5 + 0.5 * Math.Sin(_waveTick * 1.3 + 0.0) * (0.7 + _rng.NextDouble() * 0.3));
        WaveBar2.Height = 5 + 13 * (0.5 + 0.5 * Math.Sin(_waveTick * 1.1 + 1.1));
        WaveBar3.Height = 4 + 13 * (0.5 + 0.5 * Math.Sin(_waveTick * 1.5 + 2.2));
        WaveBar4.Height = 5 + 13 * (0.5 + 0.5 * Math.Sin(_waveTick * 1.2 + 0.6));
        WaveBar5.Height = 4 + 11 * (0.5 + 0.5 * Math.Sin(_waveTick * 1.4 + 1.8));
    }

    private void OnTimelineTick(object? sender, EventArgs e)
    {
        if (_isSeeking || !_mediaService.Current.IsPlaying) return;
        double dur = _mediaService.Current.DurationSeconds;
        if (dur > 0)
        {
            _displayPosition = Math.Min(dur, _displayPosition + 0.25);
            UpdateSeekbarVisuals();
            if (_showLyrics) UpdateSyncedLyricsDisplay();
        }
    }

    private void UpdateSeekbarVisuals()
    {
        double dur = _mediaService.Current.DurationSeconds;
        double pos = Math.Clamp(_displayPosition, 0, dur > 0 ? dur : _displayPosition);
        double trackW = SeekTrackHitArea.ActualWidth > 0 ? SeekTrackHitArea.ActualWidth : 328.0;
        double ratio = dur > 0 ? Math.Clamp(pos / dur, 0, 1) : 0;
        double fillW = trackW * ratio;

        bool isWave = _config.ProgressBarStyle == ProgressBarStyle.Wave;
        double barH = _config.ProgressBarStyle == ProgressBarStyle.Thick ? 8.0 : 4.0;

        SeekTrackBg.Height = barH;
        SeekTrackBg.CornerRadius = new CornerRadius(barH / 2.0);
        SeekTrackFill.Height = barH;
        SeekTrackFill.CornerRadius = new CornerRadius(barH / 2.0);

        SeekTrackFill.Visibility = isWave ? Visibility.Collapsed : Visibility.Visible;
        SeekWavePath.Visibility = isWave ? Visibility.Visible : Visibility.Collapsed;

        if (isWave)
            RenderWaveSeekbar(fillW);
        else
            SeekTrackFill.Width = fillW;

        SeekThumb.Margin = new Thickness(fillW - 5, 0, 0, 0);

        if (_isSeeking)
        {
            ScrubBubble.Visibility = Visibility.Visible;
            ScrubBubbleText.Text = FormatTime(pos);
            double bx = Math.Clamp(fillW - 18, 0, Math.Max(0, trackW - 38));
            ScrubBubble.Margin = new Thickness(bx, -14, 0, 0);
        }
        else
        {
            ScrubBubble.Visibility = Visibility.Collapsed;
        }

        ElapsedTimeText.Text = FormatTime(pos);
        TotalTimeText.Text = FormatTime(dur);
    }

    private void RenderWaveSeekbar(double fillWidth)
    {
        if (fillWidth <= 2)
        {
            SeekWavePath.Data = Geometry.Empty;
            return;
        }

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            double phase = _mediaService.Current.IsPlaying ? (_displayPosition * 5.0) : 0;
            double amp = _mediaService.Current.IsPlaying ? 3.2 : 1.0;
            double cy = 11.0;

            ctx.BeginFigure(new System.Windows.Point(0, cy + Math.Sin(phase) * amp), false, false);
            for (double x = 3; x <= fillWidth; x += 3)
            {
                double y = cy + Math.Sin(x * 0.28 + phase) * amp;
                ctx.LineTo(new System.Windows.Point(x, y), true, true);
            }
        }
        geom.Freeze();
        SeekWavePath.Data = geom;
    }

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) return "0:00";
        int total = (int)Math.Floor(seconds);
        return $"{total / 60}:{total % 60:D2}";
    }

    // =========================================================================
    // INTERACTIONS: HOVER, CLICK-TO-EXPAND, DRAG & MAGNETIC SNAP
    // =========================================================================

    private void Island_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovered = true;
        UpdateCollapsedHoverVisuals();
        UpdateWaveTimerState();
        if (_config.IsEdgeTucked && !_isExpanded)
            UpdateIslandLayout(animate: true);
    }

    private void Island_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovered = false;
        UpdateCollapsedHoverVisuals();
        UpdateWaveTimerState();
        if (_config.IsEdgeTucked && !_isExpanded)
            UpdateIslandLayout(animate: true);
    }

    private void Island_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_mediaService.Current.HasSession) return;
        float delta = e.Delta > 0 ? 0.05f : -0.05f;
        var (vol, muted, found) = AudioSessionService.AdjustAppVolume(_mediaService.Current.SourceAppId, delta);
        if (found)
        {
            e.Handled = true;
            ShowVolumeHud(vol, muted);
        }
    }

    private void MuteToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!_mediaService.Current.HasSession) return;
        var (vol, muted, found) = AudioSessionService.ToggleAppMute(_mediaService.Current.SourceAppId);
        if (found)
            ShowVolumeHud(vol, muted);
    }

    private void ShowVolumeHud(float volume, bool muted)
    {
        int pct = (int)Math.Round(volume * 100);
        MuteIconText.Text = (muted || pct == 0) ? "🔇" : (pct < 45 ? "🔉" : "🔊");
        VolumeHudText.Text = muted ? "🔇 Sessiz" : $"{MuteIconText.Text} {pct}%";
        VolumeHudToast.Visibility = Visibility.Visible;
        _volumeHudTimer.Stop();
        _volumeHudTimer.Start();
    }

    private async void LyricsToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _showLyrics = !_showLyrics;
        MusicHeaderRow.Visibility = _showLyrics ? Visibility.Collapsed : Visibility.Visible;
        LyricsViewPanel.Visibility = _showLyrics ? Visibility.Visible : Visibility.Collapsed;
        LyricsToggleBtn.Background = _showLyrics
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(65, 99, 102, 241))
            : System.Windows.Media.Brushes.Transparent;

        if (_showLyrics)
        {
            await LoadLyricsForCurrentTrackAsync();
            UpdateSyncedLyricsDisplay();
        }
    }

    private async System.Threading.Tasks.Task LoadLyricsForCurrentTrackAsync()
    {
        var snap = _mediaService.Current;
        if (!snap.HasSession) return;

        _lyricsTrackKey = snap.TrackKey;
        LyricsPrevText.Text = "";
        LyricsCurrText.Text = "Şarkı sözleri aranıyor...";
        LyricsNextText.Text = "";

        _currentLyrics = await _lyricsService.GetLyricsAsync(snap.Title, snap.Artist);
        UpdateSyncedLyricsDisplay();
    }

    private void UpdateSyncedLyricsDisplay()
    {
        if (!_showLyrics) return;
        if (_currentLyrics == null || !_currentLyrics.Found || _currentLyrics.Lines.Count == 0)
        {
            LyricsPrevText.Text = "";
            LyricsCurrText.Text = "Bu parça için şarkı sözü bulunamadı";
            LyricsNextText.Text = "";
            return;
        }

        var lines = _currentLyrics.Lines;
        int activeIdx = 0;

        if (_currentLyrics.IsSynced)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].TimeSeconds <= _displayPosition + 0.35)
                    activeIdx = i;
                else
                    break;
            }
        }

        LyricsPrevText.Text = activeIdx > 0 ? lines[activeIdx - 1].Text : "";
        LyricsCurrText.Text = lines[activeIdx].Text;
        LyricsNextText.Text = activeIdx + 1 < lines.Count ? lines[activeIdx + 1].Text : "";
    }

    private void ToggleEdgeTuck()
    {
        _config.IsEdgeTucked = !_config.IsEdgeTucked;
        if (_config.IsEdgeTucked) _isExpanded = false;
        ConfigService.Save(_config);
        SyncSettingsUi();
        UpdateIslandLayout(animate: true);
    }

    private void EdgeTuckBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ToggleEdgeTuck();
    }

    private void BarStyle_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<ProgressBarStyle>(tag, out var style))
        {
            _config.ProgressBarStyle = style;
            ConfigService.Save(_config);
            SyncSettingsUi();
            UpdateSeekbarVisuals();
        }
    }

    private void FullscreenHideCheckBox_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _config.AutoHideInFullscreen = FullscreenHideCheckBox.IsChecked == true;
        ConfigService.Save(_config);
        if (!_config.AutoHideInFullscreen && _hiddenByFullscreen)
        {
            _hiddenByFullscreen = false;
            Visibility = Visibility.Visible;
        }
    }

    private void CapturePrivacyCheckBox_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _config.HideFromCapture = CapturePrivacyCheckBox.IsChecked == true;
        ConfigService.Save(_config);
        FullscreenService.SetCapturePrivacy(_hwnd, _config.HideFromCapture);
    }

    private void OnFullscreenCheckTick(object? sender, EventArgs e)
    {
        if (!_config.AutoHideInFullscreen || _isDragging) return;
        bool fs = FullscreenService.IsFullscreenAppActive(_hwnd);
        if (fs && !_hiddenByFullscreen)
        {
            _hiddenByFullscreen = true;
            Visibility = Visibility.Hidden;
        }
        else if (!fs && _hiddenByFullscreen)
        {
            _hiddenByFullscreen = false;
            Visibility = Visibility.Visible;
        }
    }

    private void Island_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isSeeking) return;
        _isMouseDown = true;
        _isDragging = false;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _dragStartWinLeft = Left;
        _dragStartWinTop = Top;
        IslandBorder.CaptureMouse();
    }

    private void Island_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isMouseDown || e.LeftButton != MouseButtonState.Pressed) return;

        var currentScreen = PointToScreen(e.GetPosition(this));
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        double dx = (currentScreen.X - _dragStartScreen.X) / dpiX;
        double dy = (currentScreen.Y - _dragStartScreen.Y) / dpiY;

        if (!_isDragging && (Math.Abs(dx) > 6 || Math.Abs(dy) > 6))
            _isDragging = true;

        if (_isDragging)
        {
            Left = _dragStartWinLeft + dx;
            Top = _dragStartWinTop + dy;
        }
    }

    private void Island_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isMouseDown) return;
        _isMouseDown = false;
        IslandBorder.ReleaseMouseCapture();

        if (_isDragging)
        {
            _isDragging = false;
            FinishDragWithMagneticSnap();
            return;
        }

        if (!_isExpanded)
            SetExpanded(true);
    }

    private void FinishDragWithMagneticSnap()
    {
        // Compute actual screen-space top-left of IslandBorder
        var relPos = IslandBorder.TranslatePoint(new System.Windows.Point(0, 0), this);
        double islandLeft = Left + relPos.X;
        double islandTop = Top + relPos.Y;
        double islandW = IslandBorder.ActualWidth;
        double islandH = IslandBorder.ActualHeight;

        _config.MonitorIndex = DockManager.FindMonitorIndexForPoint(this, islandLeft + islandW / 2.0, islandTop + islandH / 2.0);
        var area = DockManager.GetWorkAreaDip(this, _config.MonitorIndex);

        var snapped = DockManager.DetectMagneticSnap(area, islandLeft, islandTop, islandW, islandH);
        _config.DockPosition = snapped;
        if (snapped == DockPosition.Custom)
        {
            _config.CustomX = Math.Clamp(islandLeft - DockManager.PillMargin, area.Left, Math.Max(area.Left, area.Right - DockManager.HostWidth));
            _config.CustomY = Math.Clamp(islandTop - DockManager.PillMargin, area.Top, Math.Max(area.Top, area.Bottom - DockManager.HostHeight));
        }

        ConfigService.Save(_config);
        ApplyHostWindowAnchor();
        SyncSettingsUi();
        OnSpringFrame(_spring.Width, _spring.Height, _spring.Radius);
    }

    private void ToggleExpand() => SetExpanded(!_isExpanded);

    private void SetExpanded(bool expand)
    {
        _isExpanded = expand;
        if (expand)
        {
            _currentMode = "music";
            ApplyModeView();
            Activate();
            _ = _mediaService.RefreshAsync();
        }
        UpdateIslandLayout(animate: true);
    }

    // =========================================================================
    // SEEKBAR & MEDIA CONTROLS
    // =========================================================================

    private double GetSeekSeconds(System.Windows.Input.MouseEventArgs e)
    {
        double w = SeekTrackHitArea.ActualWidth;
        double dur = _mediaService.Current.DurationSeconds;
        if (w <= 0 || dur <= 0) return 0;
        double x = Math.Clamp(e.GetPosition(SeekTrackHitArea).X, 0, w);
        return (x / w) * dur;
    }

    private void SeekTrack_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _isSeeking = true;
        SeekTrackHitArea.CaptureMouse();
        _displayPosition = GetSeekSeconds(e);
        UpdateSeekbarVisuals();
    }

    private void SeekTrack_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isSeeking) return;
        e.Handled = true;
        _displayPosition = GetSeekSeconds(e);
        UpdateSeekbarVisuals();
    }

    private async void SeekTrack_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSeeking) return;
        e.Handled = true;
        _isSeeking = false;
        SeekTrackHitArea.ReleaseMouseCapture();
        double target = GetSeekSeconds(e);
        _displayPosition = target;
        UpdateSeekbarVisuals();
        await _mediaService.SeekAsync(target);
    }

    private async void PlayPauseBtn_Click(object sender, RoutedEventArgs e) { e.Handled = true; await _mediaService.TogglePlayPauseAsync(); }
    private async void NextBtn_Click(object sender, RoutedEventArgs e) { e.Handled = true; await _mediaService.NextAsync(); }
    private async void PrevBtn_Click(object sender, RoutedEventArgs e) { e.Handled = true; await _mediaService.PreviousAsync(); }
    private void AlbumArt_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; _mediaService.FocusSourceApp(); }

    private void QuickSwitchSourceBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _mediaService.CycleActiveSession();
        _config.LockedSourceAppId = _mediaService.LockedSourceAppId;
        ConfigService.Save(_config);
    }

    // =========================================================================
    // SETUP WINDOW, MODE TOGGLE, CALENDAR & SETTINGS
    // =========================================================================

    private void OpenSettingsInIsland()
    {
        _isExpanded = true;
        _currentMode = "settings";
        _settingsTab = "connections";
        ApplyModeView();
        Activate();
        _ = _mediaService.RefreshAsync();
        UpdateIslandLayout(animate: true);
    }

    private void OpenSettingsInIsland_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenSettingsInIsland();
    }

    private void SettingsTab_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tab)
        {
            _settingsTab = tab;
            SyncSettingsUi();
        }
    }

    private void ThemePreset_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<BackgroundTheme>(tag, out var theme))
        {
            _config.BackgroundTheme = theme;
            ConfigService.Save(_config);
            ApplyBackgroundTheme();
            SyncSettingsUi();
        }
    }

    private void InIslandOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializingUi) return;
        _config.BackgroundOpacity = Math.Round(e.NewValue, 2);
        InIslandOpacityText.Text = $"{Math.Round(_config.BackgroundOpacity * 100)}%";
        ConfigService.Save(_config);
        ApplyBackgroundTheme();
    }

    private void StartupCheckBox_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        bool enable = StartupCheckBox.IsChecked == true;
        StartupService.SetEnabled(enable);
        _config.RunAtStartup = enable;
        ConfigService.Save(_config);
        _trayService.SyncState(_config);
    }

    private async void RefreshSessions_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await _mediaService.RefreshAsync();
    }

    private void RenderInIslandSessions(MediaSnapshot snap)
    {
        InIslandSessionsPanel.Children.Clear();
        if (snap.ActiveSessions == null || snap.ActiveSessions.Count == 0)
        {
            InIslandNoSessionsText.Visibility = Visibility.Visible;
            return;
        }

        InIslandNoSessionsText.Visibility = Visibility.Collapsed;
        foreach (var item in snap.ActiveSessions)
        {
            bool isLockedHere = _config.LockedSourceAppId.Equals(item.SourceAppId, StringComparison.OrdinalIgnoreCase);

            var row = new Border
            {
                Background = new SolidColorBrush(item.IsActiveSelection ? System.Windows.Media.Color.FromArgb(40, 99, 102, 241) : System.Windows.Media.Color.FromArgb(16, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(item.IsActiveSelection ? System.Windows.Media.Color.FromRgb(99, 102, 241) : System.Windows.Media.Color.FromArgb(24, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 5)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = $"{(item.IsSpotify ? "● " : "▶ ")}{item.FriendlyName} {(item.IsPlaying ? "(Çalıyor)" : "")}",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(item.IsSpotify ? System.Windows.Media.Color.FromRgb(29, 185, 84) : System.Windows.Media.Colors.White)
            });
            info.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 9.5,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(170, 255, 255, 255)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 6, 0)
            });

            Grid.SetColumn(info, 0);
            grid.Children.Add(info);

            var pickBtn = new System.Windows.Controls.Button
            {
                Content = isLockedHere ? "Seçili ✓" : "Seç",
                Height = 22,
                Padding = new Thickness(8, 0, 8, 0),
                FontSize = 10,
                Style = (Style)FindResource("DockCellBtnStyle"),
                Background = new SolidColorBrush(isLockedHere ? System.Windows.Media.Color.FromRgb(29, 185, 84) : System.Windows.Media.Color.FromArgb(30, 255, 255, 255)),
                Foreground = isLockedHere ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White
            };

            string capturedId = item.SourceAppId;
            pickBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                SetPreferredSource(PreferredSource.Auto, capturedId);
            };

            Grid.SetColumn(pickBtn, 1);
            grid.Children.Add(pickBtn);
            row.Child = grid;
            InIslandSessionsPanel.Children.Add(row);
        }
    }

    private void ModeToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _currentMode = _currentMode switch
        {
            "music" => "calendar",
            "calendar" => "settings",
            _ => "music"
        };
        ApplyModeView();
        UpdateIslandLayout(animate: true);
    }

    private void ApplyModeView()
    {
        MusicModePanel.Visibility = _currentMode == "music" ? Visibility.Visible : Visibility.Collapsed;
        CalendarModePanel.Visibility = _currentMode == "calendar" ? Visibility.Visible : Visibility.Collapsed;
        SettingsModePanel.Visibility = _currentMode == "settings" ? Visibility.Visible : Visibility.Collapsed;

        ModeToggleIcon.Data = Geometry.Parse(_currentMode switch
        {
            "music" => "M3 4h18v18H3z M16 2v4 M8 2v4 M3 10h18",
            "calendar" => "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9c.26.6.85 1 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z",
            _ => "M9 18V5l12-2v13"
        });

        if (_currentMode == "settings") SyncSettingsUi();
        if (_currentMode == "calendar") RenderCalendar();
    }

    private void CalPrevMonth_Click(object sender, RoutedEventArgs e) { e.Handled = true; _calMonth = _calMonth.AddMonths(-1); RenderCalendar(); }
    private void CalNextMonth_Click(object sender, RoutedEventArgs e) { e.Handled = true; _calMonth = _calMonth.AddMonths(1); RenderCalendar(); }

    private void RenderCalendar()
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        CalMonthLabel.Text = tr.TextInfo.ToTitleCase(_calMonth.ToString("MMMM yyyy", tr));
        CalDaysGrid.Children.Clear();

        int firstDow = (int)_calMonth.DayOfWeek;
        int daysInMonth = DateTime.DaysInMonth(_calMonth.Year, _calMonth.Month);

        for (int i = 0; i < firstDow; i++)
            CalDaysGrid.Children.Add(new Border());

        for (int day = 1; day <= daysInMonth; day++)
        {
            var date = new DateTime(_calMonth.Year, _calMonth.Month, day);
            bool isToday = date == DateTime.Today;
            bool isSel = date == _calSelected;

            var cell = new Border
            {
                Width = 22,
                Height = 20,
                CornerRadius = new CornerRadius(isToday ? 10 : 5),
                Background = isToday
                    ? System.Windows.Media.Brushes.White
                    : (isSel ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 255, 255, 255)) : System.Windows.Media.Brushes.Transparent),
                Cursor = System.Windows.Input.Cursors.Hand,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = day.ToString(),
                    FontSize = 10,
                    FontWeight = isToday ? FontWeights.Bold : FontWeights.Medium,
                    Foreground = isToday ? System.Windows.Media.Brushes.Black : new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 255, 255, 255)),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var capturedDate = date;
            cell.MouseLeftButtonUp += (_, ev) =>
            {
                ev.Handled = true;
                _calSelected = capturedDate;
                RenderCalendar();
            };

            CalDaysGrid.Children.Add(cell);
        }
    }

    private void SetDockPosition(DockPosition pos)
    {
        Dispatcher.Invoke(() =>
        {
            _config.DockPosition = pos;
            ConfigService.Save(_config);
            ApplyHostWindowAnchor();
            SyncSettingsUi();
            OnSpringFrame(_spring.Width, _spring.Height, _spring.Radius);
        });
    }

    private void SetDisplayMode(DisplayMode mode)
    {
        Dispatcher.Invoke(() =>
        {
            _config.DisplayMode = mode;
            ConfigService.Save(_config);
            ApplyHostWindowAnchor();
            SyncSettingsUi();
            OnSpringFrame(_spring.Width, _spring.Height, _spring.Radius);
        });
    }

    private void SetPreferredSource(PreferredSource source, string lockedAppId)
    {
        Dispatcher.Invoke(() =>
        {
            _config.PreferredSource = source;
            _config.LockedSourceAppId = lockedAppId;
            ConfigService.Save(_config);
            _mediaService.SetSourcePreferences(source, lockedAppId);
            SyncSettingsUi();
        });
    }

    private void DockPreset_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<DockPosition>(tag, out var pos))
            SetDockPosition(pos);
    }

    private void PillModeBtn_Click(object sender, RoutedEventArgs e) { e.Handled = true; SetDisplayMode(DisplayMode.Pill); }
    private void AttachedModeBtn_Click(object sender, RoutedEventArgs e) { e.Handled = true; SetDisplayMode(DisplayMode.Attached); }

    private void SourcePreset_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<PreferredSource>(tag, out var src))
            SetPreferredSource(src, string.Empty);
    }

    private void ConnectSpotifyBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        SetPreferredSource(PreferredSource.Spotify, string.Empty);
        MediaService.LaunchSpotify();
    }

    private void ConnectYouTubeBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        SetPreferredSource(PreferredSource.YouTube, string.Empty);
        MediaService.LaunchYouTubeMusic();
    }

    private void SyncSettingsUi()
    {
        var activeBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(99, 102, 241));
        var idleBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(20, 255, 255, 255));
        var spotifyBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 185, 84));
        var ytBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 38, 38));

        TabConnectionsPanel.Visibility = _settingsTab == "connections" ? Visibility.Visible : Visibility.Collapsed;
        TabThemePanel.Visibility = _settingsTab == "theme" ? Visibility.Visible : Visibility.Collapsed;
        TabDockPanel.Visibility = _settingsTab == "dock" ? Visibility.Visible : Visibility.Collapsed;

        TabConnectionsBtn.Background = _settingsTab == "connections" ? activeBrush : idleBrush;
        TabThemeBtn.Background = _settingsTab == "theme" ? activeBrush : idleBrush;
        TabDockBtn.Background = _settingsTab == "dock" ? activeBrush : idleBrush;

        ThemeBlurredArtBtn.Background = _config.BackgroundTheme == BackgroundTheme.BlurredArt ? activeBrush : idleBrush;
        ThemeGradientBtn.Background = _config.BackgroundTheme == BackgroundTheme.DynamicGradient ? activeBrush : idleBrush;
        ThemeGlassBtn.Background = _config.BackgroundTheme == BackgroundTheme.FrostedGlass ? activeBrush : idleBrush;
        ThemeBlackBtn.Background = _config.BackgroundTheme == BackgroundTheme.PureBlack ? activeBrush : idleBrush;

        InIslandOpacitySlider.Value = Math.Clamp(_config.BackgroundOpacity, 0.55, 1.0);
        InIslandOpacityText.Text = $"{Math.Round(InIslandOpacitySlider.Value * 100)}%";

        BarLineBtn.Background = _config.ProgressBarStyle == ProgressBarStyle.Line ? activeBrush : idleBrush;
        BarThickBtn.Background = _config.ProgressBarStyle == ProgressBarStyle.Thick ? activeBrush : idleBrush;
        BarWaveBtn.Background = _config.ProgressBarStyle == ProgressBarStyle.Wave ? activeBrush : idleBrush;

        EdgeTuckBtn.Content = _config.IsEdgeTucked ? "▶ Kenardan Çıkar" : "◀ Kenara Gizle (Tuck)";
        EdgeTuckBtn.Background = _config.IsEdgeTucked ? activeBrush : idleBrush;
        FullscreenHideCheckBox.IsChecked = _config.AutoHideInFullscreen;
        CapturePrivacyCheckBox.IsChecked = _config.HideFromCapture;
        StartupCheckBox.IsChecked = StartupService.IsEnabled();

        PillModeBtn.Background = _config.DisplayMode == DisplayMode.Pill ? activeBrush : idleBrush;
        AttachedModeBtn.Background = _config.DisplayMode == DisplayMode.Attached ? activeBrush : idleBrush;

        bool hasLock = !string.IsNullOrWhiteSpace(_config.LockedSourceAppId);
        SrcAutoBtn.Background = (!hasLock && _config.PreferredSource == PreferredSource.Auto) ? activeBrush : idleBrush;
        SrcSpotifyBtn.Background = (!hasLock && _config.PreferredSource == PreferredSource.Spotify) ? spotifyBrush : idleBrush;
        SrcYouTubeBtn.Background = (!hasLock && _config.PreferredSource == PreferredSource.YouTube) ? ytBrush : idleBrush;

        CurrentDockLabel.Text = DockManager.GetTurkishLabel(_config.DockPosition);
        RenderInIslandSessions(_mediaService.Current);

        (System.Windows.Controls.Button btn, DockPosition pos)[] dockButtons =
        {
            (DockTopLeftBtn, DockPosition.TopLeft),
            (DockTopCenterBtn, DockPosition.TopCenter),
            (DockTopRightBtn, DockPosition.TopRight),
            (DockLeftCenterBtn, DockPosition.LeftCenter),
            (DockRightCenterBtn, DockPosition.RightCenter),
            (DockBottomLeftBtn, DockPosition.BottomLeft),
            (DockBottomCenterBtn, DockPosition.BottomCenter),
            (DockBottomRightBtn, DockPosition.BottomRight)
        };

        foreach (var (btn, pos) in dockButtons)
            btn.Background = _config.DockPosition == pos ? activeBrush : idleBrush;

        _trayService.SyncState(_config);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
