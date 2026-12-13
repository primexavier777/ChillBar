using System;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using Point = System.Windows.Point;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using WinIslandNative.Models;

namespace WinIslandNative.Services;

/// <summary>
/// Fixed-host docking manager.
/// Keeps the transparent WPF Window at a fixed size (HostWidth x HostHeight) so spring animations
/// NEVER resize or reposition the OS window — completely eliminating jumping, teleporting, and edge clipping.
/// </summary>
public static class DockManager
{
    public const double PillMargin = 8.0;
    public const double SnapThreshold = 60.0;
    public const double GlowPad = 24.0;
    public const double HostWidth = 436.0;  // 380 expanded settings + 28*2 glow/margin
    public const double HostHeight = 366.0; // 310 expanded settings + 28*2 glow/margin

    public static Rect GetWorkAreaDip(Visual visual, int monitorIndex)
    {
        var screens = Screen.AllScreens;
        var screen = (monitorIndex >= 0 && monitorIndex < screens.Length)
            ? screens[monitorIndex]
            : Screen.PrimaryScreen ?? screens[0];

        var source = PresentationSource.FromVisual(visual);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        var b = screen.Bounds;
        var wa = screen.WorkingArea;

        double left = b.Left / dpiX;
        double top = b.Top / dpiY;
        double right = b.Right / dpiX;
        double bottom = wa.Bottom / dpiY;

        return new Rect(left, top, Math.Max(420, right - left), Math.Max(260, bottom - top));
    }

    public static int FindMonitorIndexForPoint(Visual visual, double dipX, double dipY)
    {
        var source = PresentationSource.FromVisual(visual);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        var pt = new System.Drawing.Point((int)(dipX * dpiX), (int)(dipY * dpiY));

        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            if (screens[i].Bounds.Contains(pt)) return i;
        }
        return 0;
    }

    /// <summary>
    /// Computes the fixed host Window's (Left, Top) strictly clamped inside the monitor work area.
    /// </summary>
    public static Point ComputeHostWindowTopLeft(
        Rect area,
        DockPosition dock,
        double customX,
        double customY)
    {
        double x = dock switch
        {
            DockPosition.TopLeft or DockPosition.LeftCenter or DockPosition.BottomLeft
                => area.Left,
            DockPosition.TopRight or DockPosition.RightCenter or DockPosition.BottomRight
                => area.Right - HostWidth,
            DockPosition.TopCenter or DockPosition.BottomCenter
                => area.Left + (area.Width - HostWidth) / 2.0,
            DockPosition.Custom when customX >= 0
                => customX,
            _ => area.Right - HostWidth
        };

        double y = dock switch
        {
            DockPosition.TopLeft or DockPosition.TopCenter or DockPosition.TopRight
                => area.Top,
            DockPosition.BottomLeft or DockPosition.BottomCenter or DockPosition.BottomRight
                => area.Bottom - HostHeight,
            DockPosition.LeftCenter or DockPosition.RightCenter
                => area.Top + (area.Height - HostHeight) / 2.0,
            DockPosition.Custom when customY >= 0
                => customY,
            _ => area.Top
        };

        // Strictly clamp host window inside screen bounds so it NEVER clips off top/bottom/left/right
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - HostWidth));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - HostHeight));

        return new Point(x, y);
    }

    /// <summary>
    /// Returns the alignment and margin of IslandBorder inside the fixed host Window so that
    /// expansion grows smoothly AWAY from the docked edge without moving the OS window.
    /// </summary>
    public static (HorizontalAlignment hAlign, VerticalAlignment vAlign, Thickness margin) GetIslandAlignment(
        DockPosition dock, DisplayMode mode)
    {
        double m = mode == DisplayMode.Attached ? 0.0 : PillMargin;

        return dock switch
        {
            DockPosition.TopLeft => (HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(m, m, 0, 0)),
            DockPosition.TopCenter => (HorizontalAlignment.Center, VerticalAlignment.Top, new Thickness(0, m, 0, 0)),
            DockPosition.TopRight => (HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, m, m, 0)),
            DockPosition.LeftCenter => (HorizontalAlignment.Left, VerticalAlignment.Center, new Thickness(m, 0, 0, 0)),
            DockPosition.RightCenter => (HorizontalAlignment.Right, VerticalAlignment.Center, new Thickness(0, 0, m, 0)),
            DockPosition.BottomLeft => (HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(m, 0, 0, m)),
            DockPosition.BottomCenter => (HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(0, 0, 0, m)),
            DockPosition.BottomRight => (HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, m, m)),
            _ => (HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(PillMargin, PillMargin, 0, 0))
        };
    }

    public static CornerRadius ComputeCornerRadius(DockPosition dock, DisplayMode mode, double r)
    {
        if (mode == DisplayMode.Pill || dock == DockPosition.Custom)
            return new CornerRadius(r);

        return dock switch
        {
            DockPosition.TopLeft => new CornerRadius(0, 0, r, 0),
            DockPosition.TopCenter => new CornerRadius(0, 0, r, r),
            DockPosition.TopRight => new CornerRadius(0, 0, 0, r),
            DockPosition.LeftCenter => new CornerRadius(0, r, r, 0),
            DockPosition.RightCenter => new CornerRadius(r, 0, 0, r),
            DockPosition.BottomLeft => new CornerRadius(0, r, 0, 0),
            DockPosition.BottomCenter => new CornerRadius(r, r, 0, 0),
            DockPosition.BottomRight => new CornerRadius(r, 0, 0, 0),
            _ => new CornerRadius(r)
        };
    }

    public static DockPosition DetectMagneticSnap(Rect area, double islandLeft, double islandTop, double islandWidth, double islandHeight)
    {
        double distLeft = islandLeft - area.Left;
        double distRight = area.Right - (islandLeft + islandWidth);
        double distTop = islandTop - area.Top;
        double distBottom = area.Bottom - (islandTop + islandHeight);

        bool nearLeft = distLeft <= SnapThreshold;
        bool nearRight = distRight <= SnapThreshold;
        bool nearTop = distTop <= SnapThreshold;
        bool nearBottom = distBottom <= SnapThreshold;

        double centerX = islandLeft + islandWidth / 2.0;

        if (nearTop && nearLeft) return DockPosition.TopLeft;
        if (nearTop && nearRight) return DockPosition.TopRight;
        if (nearTop) return centerX < area.Left + area.Width / 3.0 ? DockPosition.TopLeft
            : centerX > area.Left + area.Width * 2.0 / 3.0 ? DockPosition.TopRight
            : DockPosition.TopCenter;

        if (nearBottom && nearLeft) return DockPosition.BottomLeft;
        if (nearBottom && nearRight) return DockPosition.BottomRight;
        if (nearBottom) return centerX < area.Left + area.Width / 3.0 ? DockPosition.BottomLeft
            : centerX > area.Left + area.Width * 2.0 / 3.0 ? DockPosition.BottomRight
            : DockPosition.BottomCenter;

        if (nearLeft) return DockPosition.LeftCenter;
        if (nearRight) return DockPosition.RightCenter;

        return DockPosition.Custom;
    }

    public static string GetTurkishLabel(DockPosition pos) => pos switch
    {
        DockPosition.TopLeft => "Üst Sol",
        DockPosition.TopCenter => "Üst Orta",
        DockPosition.TopRight => "Üst Sağ",
        DockPosition.LeftCenter => "Sol Orta",
        DockPosition.RightCenter => "Sağ Orta",
        DockPosition.BottomLeft => "Alt Sol",
        DockPosition.BottomCenter => "Alt Orta",
        DockPosition.BottomRight => "Alt Sağ",
        _ => "Serbest Konum"
    };
}
