using System;
using System.Collections.Generic;

namespace WinIslandNative.Models;

public enum DockPosition
{
    TopLeft,
    TopCenter,
    TopRight,
    LeftCenter,
    RightCenter,
    BottomLeft,
    BottomCenter,
    BottomRight,
    Custom
}

public enum DisplayMode
{
    Pill,
    Attached
}

public enum PreferredSource
{
    Auto,
    Spotify,
    YouTube
}

public enum BackgroundTheme
{
    BlurredArt,
    DynamicGradient,
    FrostedGlass,
    PureBlack
}

public enum ProgressBarStyle
{
    Line,
    Thick,
    Wave
}

public class AppConfig
{
    public DisplayMode DisplayMode { get; set; } = DisplayMode.Pill;
    public DockPosition DockPosition { get; set; } = DockPosition.TopLeft;
    public PreferredSource PreferredSource { get; set; } = PreferredSource.Auto;
    public string LockedSourceAppId { get; set; } = string.Empty;
    public BackgroundTheme BackgroundTheme { get; set; } = BackgroundTheme.BlurredArt;
    public ProgressBarStyle ProgressBarStyle { get; set; } = ProgressBarStyle.Line;
    public double BackgroundOpacity { get; set; } = 0.92;
    public bool AutoHideInFullscreen { get; set; } = true;
    public bool HoverToExpand { get; set; } = true;
    public bool HideFromCapture { get; set; } = false;
    public bool IsEdgeTucked { get; set; } = false;
    public double CustomX { get; set; } = -1;
    public double CustomY { get; set; } = -1;
    public int MonitorIndex { get; set; } = 0;
    public bool RunAtStartup { get; set; } = false;
    public bool FirstRunCompleted { get; set; } = false;
}

public class SessionItem
{
    public string SourceAppId { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public bool IsPlaying { get; set; }
    public bool IsSpotify { get; set; }
    public bool IsActiveSelection { get; set; }
}

public class MediaSnapshot
{
    public bool HasSession { get; set; }
    public bool IsPlaying { get; set; }
    public bool HasSpotifySession { get; set; }
    public bool HasBrowserSession { get; set; }
    public List<SessionItem> ActiveSessions { get; set; } = new();
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string SourceAppId { get; set; } = string.Empty;
    public double PositionSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
    public System.Windows.Media.Imaging.BitmapImage? Artwork { get; set; }
    public System.Windows.Media.Color AccentColor { get; set; } = System.Windows.Media.Colors.White;

    public bool IsSpotify => SourceAppId.Contains("spotify", StringComparison.OrdinalIgnoreCase);
    public string TrackKey => $"{SourceAppId}|{Title}|{Artist}|{(int)DurationSeconds}";
}
