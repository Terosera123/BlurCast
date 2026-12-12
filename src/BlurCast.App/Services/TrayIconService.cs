using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using BlurCast.Core.Services;

namespace BlurCast.App.Services;

public sealed record TrayState(
    bool StreamActive,
    bool Paused,
    bool BlurEnabled,
    int BlurIntensity,
    bool LaunchAtStartup,
    bool AutoStartOnDiscordShare,
    string StateText,
    bool DiscordSharing);

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Icon _sourceIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _streamItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _blurItem;
    private readonly ToolStripMenuItem _maxBlurItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _shareAutoItem;
    private readonly ToolStripMenuItem _exitItem;
    private bool _disposed;

    public TrayIconService(
        Action open,
        Action toggleStream,
        Action pauseResume,
        Action toggleBlur,
        Action maxBlur,
        Action openLogs,
        Action exit,
        Action<bool> setLaunchAtStartup,
        Action<bool> setAutoShare)
    {
        _sourceIcon = LoadIcon();
        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
            RenderMode = ToolStripRenderMode.System,
            Font = System.Drawing.SystemFonts.MenuFont
        };

        _openItem = new ToolStripMenuItem("Open BlurCast") { Font = new System.Drawing.Font(System.Drawing.SystemFonts.MenuFont!, System.Drawing.FontStyle.Bold) };
        _openItem.Click += (_, _) => Safe(open);
        _streamItem = new ToolStripMenuItem("Start stream") { CheckOnClick = false };
        _streamItem.Click += (_, _) => Safe(toggleStream);
        _pauseItem = new ToolStripMenuItem("Pause") { CheckOnClick = false };
        _pauseItem.Click += (_, _) => Safe(pauseResume);
        _blurItem = new ToolStripMenuItem("Blur: ON") { CheckOnClick = false };
        _blurItem.Click += (_, _) => Safe(toggleBlur);
        _maxBlurItem = new ToolStripMenuItem("Max blur (100%)") { CheckOnClick = false };
        _maxBlurItem.Click += (_, _) => Safe(maxBlur);
        _startupItem = new ToolStripMenuItem("Start with Windows") { CheckOnClick = false };
        _startupItem.Click += (_, _) => Safe(() => setLaunchAtStartup(!_startupItem.Checked));
        _shareAutoItem = new ToolStripMenuItem("Auto-start on Discord share") { CheckOnClick = false };
        _shareAutoItem.Click += (_, _) => Safe(() => setAutoShare(!_shareAutoItem.Checked));
        var logsItem = new ToolStripMenuItem("Open logs");
        logsItem.Click += (_, _) => Safe(openLogs);
        _exitItem = new ToolStripMenuItem("Exit BlurCast");
        _exitItem.Click += (_, _) => Safe(exit);

        _menu.Items.Add(_openItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_streamItem);
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(_blurItem);
        _menu.Items.Add(_maxBlurItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_shareAutoItem);
        _menu.Items.Add(_startupItem);
        _menu.Items.Add(logsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        _icon = new NotifyIcon
        {
            Icon = _sourceIcon,
            Text = "BlurCast — idle",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => Safe(open);
        _icon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left) Safe(open);
        };
    }

    public void Update(TrayState state)
    {
        if (_disposed) return;
        try
        {
            _streamItem.Text = state.StreamActive ? "Stop stream" : "Start stream";
            _streamItem.Enabled = true;
            _pauseItem.Text = state.Paused ? "Resume" : "Pause";
            _pauseItem.Enabled = state.StreamActive;
            _blurItem.Text = state.BlurEnabled ? "Blur: ON" : "Blur: OFF";
            _blurItem.Enabled = true;
            _maxBlurItem.Enabled = true;
            _streamItem.Checked = state.StreamActive;
            _pauseItem.Checked = state.Paused;
            _blurItem.Checked = state.BlurEnabled;
            _maxBlurItem.Checked = state.BlurIntensity >= 100;
            _startupItem.Checked = state.LaunchAtStartup;
            _shareAutoItem.Checked = state.AutoStartOnDiscordShare;
            var shareText = state.DiscordSharing ? " · Discord share detected" : string.Empty;
            var text = $"BlurCast — {state.StateText}{shareText}";
            _icon.Text = text.Length <= 63 ? text : text[..60] + "...";
        }
        catch (Exception ex)
        {
            AppLog.Debug($"Tray update failed: {ex.Message}");
        }
    }

    private static void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) { AppLog.Warn($"Tray action failed: {ex.Message}"); }
    }

    private static Icon LoadIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/blurcast.ico"));
            if (resource is not null)
                return new Icon(resource.Stream);
        }
        catch (Exception ex)
        {
            AppLog.Debug($"Tray icon resource unavailable: {ex.Message}");
        }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _sourceIcon.Dispose();
    }
}




