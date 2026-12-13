using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Color = System.Windows.Media.Color;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using WinIslandNative.Models;

namespace WinIslandNative.Services;

/// <summary>
/// Native in-process WinRT SMTC manager supporting live multi-session enumeration,
/// explicit app locking (Spotify vs YouTube/Browser), and 1-click source switching.
/// </summary>
public sealed class MediaService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private string _lastArtworkKey = string.Empty;
    private int _lastArtworkHash;
    private BitmapImage? _cachedArtwork;
    private Color _cachedAccent = Colors.White;
    private MediaSnapshot? _lastValidYouTubeSnapshot;
    private bool _disposed;

    public event Action<MediaSnapshot>? MediaUpdated;
    public MediaSnapshot Current { get; private set; } = new();
    public PreferredSource PreferredSource { get; private set; } = PreferredSource.Auto;
    public string LockedSourceAppId { get; private set; } = string.Empty;

    public void SetSourcePreferences(PreferredSource source, string? lockedAppId = null)
    {
        PreferredSource = source;
        LockedSourceAppId = lockedAppId ?? string.Empty;
        _ = RefreshAsync();
    }

    public void CycleActiveSession()
    {
        var list = Current.ActiveSessions;
        if (list.Count < 2) return;

        int idx = list.FindIndex(s => s.SourceAppId.Equals(Current.SourceAppId, StringComparison.OrdinalIgnoreCase));
        int nextIdx = (idx + 1) % list.Count;
        var next = list[nextIdx];
        PreferredSource = PreferredSource.Auto;
        LockedSourceAppId = next.SourceAppId;
        _ = RefreshAsync();
    }

    public static void LaunchSpotify()
    {
        try
        {
            Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://open.spotify.com") { UseShellExecute = true });
            }
            catch { }
        }
    }

    public static void LaunchYouTubeMusic()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.youtube.com") { UseShellExecute = true });
        }
        catch { }
    }

    public async Task InitializeAsync()
    {
        try
        {
            _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _sessionManager.SessionsChanged += OnSessionsChanged;
            _sessionManager.CurrentSessionChanged += OnSessionsChanged;
            await RefreshAsync();
        }
        catch
        {
            // SMTC unavailable
        }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args)
    {
        _ = RefreshAsync();
    }

    private void OnSessionPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshAsync();
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (ReferenceEquals(_activeSession, session)) return;

        if (_activeSession != null)
        {
            try
            {
                _activeSession.MediaPropertiesChanged -= OnSessionPropertiesChanged;
                _activeSession.PlaybackInfoChanged -= OnSessionPropertiesChanged;
                _activeSession.TimelinePropertiesChanged -= OnSessionPropertiesChanged;
            }
            catch { }
        }

        _activeSession = session;

        if (_activeSession != null)
        {
            try
            {
                _activeSession.MediaPropertiesChanged += OnSessionPropertiesChanged;
                _activeSession.PlaybackInfoChanged += OnSessionPropertiesChanged;
                _activeSession.TimelinePropertiesChanged += OnSessionPropertiesChanged;
            }
            catch { }
        }
    }

    public async Task RefreshAsync()
    {
        if (_disposed || _sessionManager == null) return;
        if (!await _updateLock.WaitAsync(0)) return;

        try
        {
            var sessions = _sessionManager.GetSessions();
            if (sessions == null || sessions.Count == 0)
            {
                AttachSession(null);
                Publish(new MediaSnapshot { HasSession = false });
                return;
            }

            GlobalSystemMediaTransportControlsSession? bestSession = null;
            GlobalSystemMediaTransportControlsSessionMediaProperties? bestProps = null;
            int bestScore = int.MinValue;
            bool hasSpotifySession = false;
            bool hasBrowserSession = false;
            bool sawBlockedSocialSession = false;
            var activeList = new List<SessionItem>();

            foreach (var session in sessions)
            {
                try
                {
                    var props = await session.TryGetMediaPropertiesAsync();
                    if (props == null || string.IsNullOrWhiteSpace(props.Title))
                        continue;

                    string appId = session.SourceAppUserModelId ?? string.Empty;
                    bool isSpotify = IsSpotifySource(appId);
                    bool isBrowser = IsBrowserSource(appId);

                    if (isSpotify) hasSpotifySession = true;
                    if (isBrowser) hasBrowserSession = true;

                    // Global filter: ChillBar ONLY tracks YouTube & Spotify (never TikTok/Instagram/Twitch/Netflix/etc. in ANY mode!)
                    if (isBrowser && IsNonYouTubeSocialMedia(props.Title, props.Artist))
                    {
                        sawBlockedSocialSession = true;
                        continue;
                    }

                    var playback = session.GetPlaybackInfo();
                    bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                    activeList.Add(new SessionItem
                    {
                        SourceAppId = appId,
                        FriendlyName = GetFriendlySourceName(appId),
                        Title = props.Title ?? string.Empty,
                        Artist = string.IsNullOrWhiteSpace(props.Artist) ? GetFriendlySourceName(appId) : props.Artist,
                        IsPlaying = playing,
                        IsSpotify = isSpotify
                    });

                    int score = playback.PlaybackStatus switch
                    {
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => 30,
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => 20,
                        _ => 10
                    };

                    // Explicit locked app takes absolute priority if present
                    if (!string.IsNullOrWhiteSpace(LockedSourceAppId))
                    {
                        if (appId.Equals(LockedSourceAppId, StringComparison.OrdinalIgnoreCase))
                            score += 500;
                    }
                    else if (PreferredSource == PreferredSource.Spotify)
                    {
                        if (isSpotify || (isBrowser && IsSpotifyWebRunning(props.Title ?? ""))) score += 200;
                        else continue;
                    }
                    else if (PreferredSource == PreferredSource.YouTube)
                    {
                        if (isBrowser) score += 200;
                        else continue;
                    }
                    else
                    {
                        // Auto mode: ONLY Spotify (desktop or web) and YouTube (browser)
                        if (!isSpotify && !isBrowser) continue;
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestSession = session;
                        bestProps = props;
                    }
                }
                catch
                {
                    // Skip broken session
                }
            }

            if (bestSession == null || bestProps == null)
            {
                // If TikTok/Instagram temporarily hijacked the browser's single SMTC slot in Auto or YouTube mode,
                // keep the last YouTube/Spotify track PLAYING with live extrapolated timeline instead of freezing!
                if (sawBlockedSocialSession && (PreferredSource == PreferredSource.YouTube || PreferredSource == PreferredSource.Auto) && _lastValidYouTubeSnapshot != null)
                {
                    Publish(CreateExtrapolatedSnapshot(_lastValidYouTubeSnapshot, hasSpotifySession, activeList, DateTime.UtcNow));
                    return;
                }

                AttachSession(null);
                Publish(new MediaSnapshot
                {
                    HasSession = false,
                    HasSpotifySession = hasSpotifySession,
                    HasBrowserSession = hasBrowserSession,
                    ActiveSessions = activeList
                });
                return;
            }

            AttachSession(bestSession);

            string selectedId = bestSession.SourceAppUserModelId ?? string.Empty;
            foreach (var item in activeList)
                item.IsActiveSelection = item.SourceAppId.Equals(selectedId, StringComparison.OrdinalIgnoreCase);

            var pb = bestSession.GetPlaybackInfo();
            var tl = bestSession.GetTimelineProperties();
            bool isPlaying = pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            string title = bestProps.Title ?? string.Empty;
            string artist = bestProps.Artist ?? string.Empty;
            string artKey = $"{selectedId}|{title}|{artist}";

            // Always check thumbnail bytes so late-loading browser covers (Spotify Web / YouTube) update immediately
            var (freshArt, freshHash) = await LoadThumbnailAsync(bestProps.Thumbnail);
            if (artKey != _lastArtworkKey || freshHash != _lastArtworkHash)
            {
                _lastArtworkKey = artKey;
                _lastArtworkHash = freshHash;
                _cachedArtwork = freshArt;
                _cachedAccent = ColorExtractor.ExtractDominantColor(_cachedArtwork);
            }

            // Detect Spotify Web Player running inside a browser (e.g. Opera/Chrome open.spotify.com)
            bool isSpotifyWeb = isBrowserSession(selectedId) && IsSpotifyWebRunning(title);
            string effectiveSourceId = isSpotifyWeb ? "Spotify.Web" : selectedId;

            double duration = Math.Max(0, tl.EndTime.TotalSeconds - tl.StartTime.TotalSeconds);
            double position = Math.Max(0, tl.Position.TotalSeconds - tl.StartTime.TotalSeconds);
            if (duration > 0 && position > duration) position = duration;

            var snap = new MediaSnapshot
            {
                HasSession = true,
                IsPlaying = isPlaying,
                HasSpotifySession = hasSpotifySession || isSpotifyWeb,
                HasBrowserSession = hasBrowserSession,
                ActiveSessions = activeList,
                Title = title,
                Artist = string.IsNullOrWhiteSpace(artist) ? GetFriendlySourceName(effectiveSourceId) : artist,
                SourceAppId = effectiveSourceId,
                PositionSeconds = position,
                DurationSeconds = duration,
                LastUpdatedUtc = DateTime.UtcNow,
                Artwork = _cachedArtwork,
                AccentColor = _cachedAccent
            };

            if (!isSpotifyWeb && isBrowserSession(selectedId) && !IsNonYouTubeSocialMedia(title, artist))
                _lastValidYouTubeSnapshot = snap;

            Publish(snap);
        }
        catch
        {
            // Ignore transient WinRT errors
        }
        finally
        {
            _updateLock.Release();
        }
    }

    private static async Task<(BitmapImage? image, int hash)> LoadThumbnailAsync(Windows.Storage.Streams.IRandomAccessStreamReference? thumbRef)
    {
        if (thumbRef == null) return (null, 0);
        try
        {
            using var winrtStream = await thumbRef.OpenReadAsync();
            if (winrtStream.Size > 5 * 1024 * 1024) return (null, 0); // Cap artwork stream at 5 MB
            using var netStream = winrtStream.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms);
            if (ms.Length == 0) return (null, 0);

            byte[] raw = ms.ToArray();
            int hash = raw.Length;
            int step = Math.Max(1, raw.Length / 64);
            for (int i = 0; i < raw.Length; i += step)
                hash = unchecked(hash * 31 + raw[i]);

            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 240;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return (bmp, hash);
        }
        catch
        {
            return (null, 0);
        }
    }

    private static bool isBrowserSession(string sourceId) => IsBrowserSource(sourceId);

    private static bool IsSpotifyWebRunning(string trackTitle)
    {
        try
        {
            foreach (string proc in new[] { "opera", "chrome", "msedge", "firefox", "brave", "vivaldi" })
            {
                foreach (var p in Process.GetProcessesByName(proc))
                {
                    string wt = p.MainWindowTitle;
                    if (string.IsNullOrWhiteSpace(wt)) continue;
                    // Spotify Web tab title format: "Song • Artist" or contains "Spotify"
                    if (wt.Contains("Spotify", StringComparison.OrdinalIgnoreCase) ||
                        (wt.Contains('•') && !string.IsNullOrWhiteSpace(trackTitle) && wt.Contains(trackTitle, StringComparison.OrdinalIgnoreCase)))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    private void Publish(MediaSnapshot snapshot)
    {
        Current = snapshot;
        MediaUpdated?.Invoke(snapshot);
    }

    public async Task TogglePlayPauseAsync()
    {
        if (_activeSession == null) return;
        try { await _activeSession.TryTogglePlayPauseAsync(); } catch { }
        await RefreshAsync();
    }

    public async Task NextAsync()
    {
        if (_activeSession == null) return;
        try { await _activeSession.TrySkipNextAsync(); } catch { }
        await Task.Delay(150);
        await RefreshAsync();
    }

    public async Task PreviousAsync()
    {
        if (_activeSession == null) return;
        try { await _activeSession.TrySkipPreviousAsync(); } catch { }
        await Task.Delay(150);
        await RefreshAsync();
    }

    public async Task SeekAsync(double targetSeconds)
    {
        if (_activeSession == null) return;
        try
        {
            var tl = _activeSession.GetTimelineProperties();
            long ticks = tl.StartTime.Ticks + TimeSpan.FromSeconds(Math.Max(0, targetSeconds)).Ticks;
            await _activeSession.TryChangePlaybackPositionAsync(ticks);
        }
        catch { }
        await RefreshAsync();
    }

    public void FocusSourceApp()
    {
        string source = Current.SourceAppId;
        if (string.IsNullOrWhiteSpace(source)) return;

        string lower = source.ToLowerInvariant();
        string? procName = null;
        if (lower.Contains("chrome")) procName = "chrome";
        else if (lower.Contains("msedge") || lower.Contains("edge")) procName = "msedge";
        else if (lower.Contains("firefox")) procName = "firefox";
        else if (lower.Contains("brave")) procName = "brave";
        else if (lower.Contains("opera")) procName = "opera";
        else if (lower.Contains("spotify")) procName = "Spotify";
        else if (lower.Contains("vlc")) procName = "vlc";
        else if (lower.Contains("applemusic")) procName = "AppleMusic";
        else if (lower.EndsWith(".exe")) procName = Path.GetFileNameWithoutExtension(source);

        if (string.IsNullOrWhiteSpace(procName)) return;

        try
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                if (p.MainWindowHandle != IntPtr.Zero)
                {
                    if (IsIconic(p.MainWindowHandle))
                        ShowWindow(p.MainWindowHandle, SW_RESTORE);
                    SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
            }
        }
        catch { }
    }

    public static bool IsSpotifySource(string source) =>
        !string.IsNullOrWhiteSpace(source) && source.Contains("spotify", StringComparison.OrdinalIgnoreCase);

    public static MediaSnapshot CreateExtrapolatedSnapshot(
        MediaSnapshot previous,
        bool hasSpotifySession,
        List<SessionItem> activeList,
        DateTime nowUtc)
    {
        double elapsed = previous.IsPlaying
            ? Math.Max(0, (nowUtc - previous.LastUpdatedUtc).TotalSeconds)
            : 0;
        double livePos = previous.PositionSeconds + elapsed;
        if (previous.DurationSeconds > 0 && livePos > previous.DurationSeconds)
            livePos = previous.DurationSeconds;

        return new MediaSnapshot
        {
            HasSession = true,
            IsPlaying = previous.IsPlaying,
            HasSpotifySession = hasSpotifySession,
            HasBrowserSession = true,
            ActiveSessions = activeList,
            Title = previous.Title,
            Artist = previous.Artist,
            SourceAppId = previous.SourceAppId,
            PositionSeconds = livePos,
            DurationSeconds = previous.DurationSeconds,
            LastUpdatedUtc = nowUtc,
            Artwork = previous.Artwork,
            AccentColor = previous.AccentColor
        };
    }

    public static bool IsNonYouTubeSocialMedia(string? title, string? artist)
    {
        string combined = $"{title ?? ""} {artist ?? ""}".ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(combined)) return false;

        string[] blocked =
        {
            "tiktok", "make your day", "instagram", "facebook", "twitter",
            "x.com", "twitch", "netflix", "disney+", "prime video",
            "reddit", "kick.com", "dailymotion", "vimeo"
        };

        foreach (string b in blocked)
        {
            if (combined.Contains(b)) return true;
        }
        return false;
    }

    public static bool IsBrowserSource(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        string s = source.ToLowerInvariant();
        return s.Contains("chrome") || s.Contains("edge") || s.Contains("firefox") || s.Contains("brave") || s.Contains("opera") || s.Contains("vivaldi");
    }

    public static string GetFriendlySourceName(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "Media Player";
        string s = source.ToLowerInvariant();
        if (s == "spotify.web") return "Spotify Web";
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("apple") || s.Contains("itunes")) return "Apple Music";
        if (s.Contains("chrome")) return "Chrome";
        if (s.Contains("edge") || s.Contains("msedge")) return "Edge";
        if (s.Contains("firefox")) return "Firefox";
        if (s.Contains("brave")) return "Brave";
        if (s.Contains("opera")) return "Opera";
        if (s.Contains("vlc")) return "VLC";
        return "Media Player";
    }

    private const int SW_RESTORE = 9;
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);

    public void Dispose()
    {
        _disposed = true;
        AttachSession(null);
        if (_sessionManager != null)
        {
            _sessionManager.SessionsChanged -= OnSessionsChanged;
            _sessionManager.CurrentSessionChanged -= OnSessionsChanged;
        }
        _updateLock.Dispose();
    }
}
