using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WinIslandNative.Models;

namespace WinIslandNative.Services;

public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private IntPtr _hIcon;
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _pillModeItem;
    private readonly ToolStripMenuItem _attachedModeItem;
    private readonly ToolStripMenuItem _srcAutoItem;
    private readonly ToolStripMenuItem _srcSpotifyItem;
    private readonly ToolStripMenuItem _srcYouTubeItem;

    public event Action<DockPosition>? DockSelected;
    public event Action<DisplayMode>? DisplayModeSelected;
    public event Action<PreferredSource>? SourceSelected;
    public event Action? OpenSetupWindowRequested;
    public event Action? LaunchSpotifyRequested;
    public event Action? ToggleExpandRequested;
    public event Action? ToggleTuckRequested;
    public event Action<bool>? StartupToggled;
    public event Action? ExitRequested;

    public TrayService(AppConfig config)
    {
        _trayIcon = CreatePillIcon(out _hIcon);

        var menu = new ContextMenuStrip();

        var toggleItem = new ToolStripMenuItem("Genişlet / Daralt");
        toggleItem.Click += (_, _) => ToggleExpandRequested?.Invoke();
        menu.Items.Add(toggleItem);

        var tuckItem = new ToolStripMenuItem("Kenara Gizle / Çıkar");
        tuckItem.Click += (_, _) => ToggleTuckRequested?.Invoke();
        menu.Items.Add(tuckItem);

        var setupItem = new ToolStripMenuItem("Bağlantılar & Ayarlar");
        setupItem.Click += (_, _) => OpenSetupWindowRequested?.Invoke();
        menu.Items.Add(setupItem);

        menu.Items.Add(new ToolStripSeparator());

        // Screen edge docking submenu
        var dockMenu = new ToolStripMenuItem("Ekrana Yapıştır (Konum)");
        DockPosition[] presets =
        {
            DockPosition.TopLeft, DockPosition.TopCenter, DockPosition.TopRight,
            DockPosition.LeftCenter, DockPosition.RightCenter,
            DockPosition.BottomLeft, DockPosition.BottomCenter, DockPosition.BottomRight
        };

        foreach (var pos in presets)
        {
            var item = new ToolStripMenuItem(DockManager.GetTurkishLabel(pos)) { Tag = pos };
            item.Click += (_, _) => DockSelected?.Invoke(pos);
            dockMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(dockMenu);

        // Display mode submenu
        var modeMenu = new ToolStripMenuItem("Görünüm Modu");
        _pillModeItem = new ToolStripMenuItem("Kapsül (Yüzen)") { Checked = config.DisplayMode == DisplayMode.Pill };
        _pillModeItem.Click += (_, _) => DisplayModeSelected?.Invoke(DisplayMode.Pill);
        _attachedModeItem = new ToolStripMenuItem("Kenara Yapışık (Notch)") { Checked = config.DisplayMode == DisplayMode.Attached };
        _attachedModeItem.Click += (_, _) => DisplayModeSelected?.Invoke(DisplayMode.Attached);
        modeMenu.DropDownItems.Add(_pillModeItem);
        modeMenu.DropDownItems.Add(_attachedModeItem);
        menu.Items.Add(modeMenu);

        // Music source submenu (Auto / Spotify / YouTube)
        var sourceMenu = new ToolStripMenuItem("Müzik Kaynağı");
        _srcAutoItem = new ToolStripMenuItem("Otomatik (Spotify + YouTube)") { Checked = config.PreferredSource == PreferredSource.Auto };
        _srcAutoItem.Click += (_, _) => SourceSelected?.Invoke(PreferredSource.Auto);
        _srcSpotifyItem = new ToolStripMenuItem("Sadece Spotify") { Checked = config.PreferredSource == PreferredSource.Spotify };
        _srcSpotifyItem.Click += (_, _) => SourceSelected?.Invoke(PreferredSource.Spotify);
        _srcYouTubeItem = new ToolStripMenuItem("Sadece YouTube / Tarayıcı") { Checked = config.PreferredSource == PreferredSource.YouTube };
        _srcYouTubeItem.Click += (_, _) => SourceSelected?.Invoke(PreferredSource.YouTube);
        sourceMenu.DropDownItems.Add(_srcAutoItem);
        sourceMenu.DropDownItems.Add(_srcSpotifyItem);
        sourceMenu.DropDownItems.Add(_srcYouTubeItem);
        sourceMenu.DropDownItems.Add(new ToolStripSeparator());
        var openSpotifyItem = new ToolStripMenuItem("Spotify'ı Aç / Bağlan");
        openSpotifyItem.Click += (_, _) => LaunchSpotifyRequested?.Invoke();
        sourceMenu.DropDownItems.Add(openSpotifyItem);
        menu.Items.Add(sourceMenu);

        _startupItem = new ToolStripMenuItem("Windows ile Başlat")
        {
            CheckOnClick = true,
            Checked = StartupService.IsEnabled()
        };
        _startupItem.Click += (_, _) => StartupToggled?.Invoke(_startupItem.Checked);
        menu.Items.Add(_startupItem);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Çıkış");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "ChillBar",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ToggleExpandRequested?.Invoke();
        };
    }

    public void SyncState(AppConfig config)
    {
        _pillModeItem.Checked = config.DisplayMode == DisplayMode.Pill;
        _attachedModeItem.Checked = config.DisplayMode == DisplayMode.Attached;
        _srcAutoItem.Checked = config.PreferredSource == PreferredSource.Auto;
        _srcSpotifyItem.Checked = config.PreferredSource == PreferredSource.Spotify;
        _srcYouTubeItem.Checked = config.PreferredSource == PreferredSource.YouTube;
        _startupItem.Checked = StartupService.IsEnabled();
    }

    private static Icon CreatePillIcon(out IntPtr hIcon)
    {
        hIcon = IntPtr.Zero;
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                var extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted != null) return extracted;
            }
        }
        catch { }

        // Fallback: violet -> cyan gradient squircle with 3 white equalizer bars
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var path = new GraphicsPath();
        path.AddArc(2, 2, 10, 10, 180, 90);
        path.AddArc(20, 2, 10, 10, 270, 90);
        path.AddArc(20, 20, 10, 10, 0, 90);
        path.AddArc(2, 20, 10, 10, 90, 90);
        path.CloseFigure();

        using var grad = new LinearGradientBrush(
            new PointF(2, 2), new PointF(30, 30),
            Color.FromArgb(255, 124, 58, 237),
            Color.FromArgb(255, 6, 182, 212));
        g.FillPath(grad, path);

        using var white = new SolidBrush(Color.White);
        g.FillRectangle(white, 8, 12, 3.5f, 10f);
        g.FillRectangle(white, 14.2f, 7, 3.5f, 18f);
        g.FillRectangle(white, 20.5f, 10, 3.5f, 13f);

        hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }
}
