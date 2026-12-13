using System;
using System.Runtime.InteropServices;
using System.Text;

namespace WinIslandNative.Services;

/// <summary>
/// Detects fullscreen games/videos on the target monitor and supports Windows capture privacy
/// (WDA_EXCLUDEFROMCAPTURE) so ChillBar stays hidden from screenshots & OBS recordings when toggled.
/// </summary>
public static class FullscreenService
{
    public static bool IsFullscreenAppActive(IntPtr ownHwnd)
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == ownHwnd) return false;

            // Ignore desktop shell windows (Progman, WorkerW, Shell_TrayWnd)
            var cls = new StringBuilder(128);
            GetClassName(fg, cls, cls.Capacity);
            string className = cls.ToString();
            if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
                return false;

            if (!GetWindowRect(fg, out RECT winRect)) return false;

            IntPtr monitor = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return false;

            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref mi)) return false;

            // Window covers entire monitor bounds (tolerance 2px)
            return winRect.Left <= mi.rcMonitor.Left + 2 &&
                   winRect.Top <= mi.rcMonitor.Top + 2 &&
                   winRect.Right >= mi.rcMonitor.Right - 2 &&
                   winRect.Bottom >= mi.rcMonitor.Bottom - 2;
        }
        catch
        {
            return false;
        }
    }

    public static void SetCapturePrivacy(IntPtr hwnd, bool hideFromCapture)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            SetWindowDisplayAffinity(hwnd, hideFromCapture ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }
        catch { }
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
}
