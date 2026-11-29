using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using KeyboardStudio.Platform.OS;

namespace KeyboardStudio.Engine;

/// <summary>
/// Notification-area icon: shows engine state and gives a mouse-only way to pause remapping,
/// switch profiles, open the app or exit — usable even if a mapping made the keyboard unusable.
/// </summary>
internal sealed class TrayController : IDisposable
{
    private readonly EngineHost _host;
    private readonly Action _exit;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _status;
    private readonly ToolStripMenuItem _pause;
    private readonly ToolStripMenuItem _profiles;
    private readonly SynchronizationContext _ui;
    private int _refreshQueued;

    public TrayController(EngineHost host, Action exit)
    {
        _host = host;
        _exit = exit;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        var open = new ToolStripMenuItem("Open Keyboard Studio", null, (_, _) => OpenApp()) { Font = new Font(SystemFonts.MenuFont ?? SystemFonts.DefaultFont, FontStyle.Bold) };
        _status = new ToolStripMenuItem("Starting…") { Enabled = false };
        _pause = new ToolStripMenuItem("Pause remapping", null, (_, _) => TogglePause());
        _profiles = new ToolStripMenuItem("Active profile");
        var exitItem = new ToolStripMenuItem("Exit engine", null, (_, _) => _exit());

        _menu.Items.AddRange([open, new ToolStripSeparator(), _status, _pause, _profiles, new ToolStripSeparator(), exitItem]);
        _menu.Opening += (_, _) => Refresh();

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Keyboard Studio",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenApp();
        };

        _host.StateChanged += QueueRefresh;
        _host.Notify += (title, text) => _ui.Post(_ => _icon.ShowBalloonTip(4000, title, text, ToolTipIcon.Info), null);
        Refresh();
    }

    private static Icon LoadIcon()
    {
        using var stream = typeof(TrayController).Assembly.GetManifestResourceStream("KeyboardStudio.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream, SystemInformation.SmallIconSize);
    }

    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;
        _ui.Post(_ =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            Refresh();
        }, null);
    }

    private void Refresh()
    {
        var settings = _host.Settings;
        var paused = _host.Paused;
        var effective = _host.EffectiveProfile;

        string state;
        if (paused) state = "Remapping paused";
        else if (_host.ForegroundUnreachable) state = "Not active in the focused admin window";
        else state = _host.MatchedApp is null ? $"Remapping on · {effective.Name}" : $"Remapping on · {effective.Name} ({_host.MatchedApp})";
        _status.Text = state;
        _pause.Checked = paused;

        _profiles.DropDownItems.Clear();
        foreach (var p in settings.Profiles)
        {
            var id = p.Id;
            var item = new ToolStripMenuItem(p.Name, null, (_, _) => Task.Run(() => _host.SetActiveProfile(id)))
            {
                Checked = p.Id == settings.ActiveProfileId,
            };
            _profiles.DropDownItems.Add(item);
        }

        var tip = paused ? "Keyboard Studio — paused" : $"Keyboard Studio — {effective.Name}";
        _icon.Text = tip.Length > 120 ? tip[..120] : tip;
    }

    private void TogglePause()
    {
        var enable = _host.Paused;
        Task.Run(() => _host.PersistEnabled(enable));
    }

    private void OpenApp()
    {
        var exe = AppPaths.AppExecutable;
        if (!File.Exists(exe))
        {
            _icon.ShowBalloonTip(3000, "Keyboard Studio", "The Keyboard Studio app was not found next to the engine.", ToolTipIcon.Warning);
            return;
        }

        try
        {
            if (ProcessInfo.IsCurrentProcessElevated) ShellLauncher.Launch(exe, null);
            else Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _icon.ShowBalloonTip(3000, "Keyboard Studio", ex.Message, ToolTipIcon.Warning);
        }
    }

    public void Dispose()
    {
        _host.StateChanged -= QueueRefresh;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
