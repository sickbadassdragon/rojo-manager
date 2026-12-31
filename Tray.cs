using System.Diagnostics;
using Avalonia.Controls;
#if WINDOWS
using Avalonia.Platform;
using Forms = System.Windows.Forms;
#endif

namespace RojoManager;

/// <summary>What the tray icon can do, and what it shows.</summary>
sealed record TrayActions(Action Open, Func<IReadOnlyList<Server>> Active, Func<Task> Quit);

interface ITray : IDisposable
{
    void Notify(string title, string text, bool warning = false);

    /// <summary>Called when a server starts or stops.</summary>
    void Refresh();
}

static class Tray
{
    public static ITray Create(TrayActions actions)
    {
#if WINDOWS
        return new WindowsTray(actions);
#else
        return new DesktopTray(actions);
#endif
    }

    /// <summary>Whether this desktop shows tray icons. GNOME only does with an extension, which Ubuntu includes.</summary>
    public static async Task<bool> IsShownAsync()
    {
#if WINDOWS
        return await Task.FromResult(true);
#else
        try { return (await Tmds.DBus.Protocol.DBusConnection.Session.ListServicesAsync()).Contains("org.kde.StatusNotifierWatcher"); }
        catch (Exception e) when (e is Tmds.DBus.Protocol.DBusExceptionBase or IOException or InvalidOperationException) { return false; }
#endif
    }

    static string Summary(int running) => running switch { 0 => "Rojo Manager", 1 => "Rojo Manager: 1 server running", _ => $"Rojo Manager: {running} servers running" };

#if WINDOWS
    sealed class WindowsTray : ITray
    {
        readonly Forms.NotifyIcon _icon;
        readonly TrayActions _actions;

        public WindowsTray(TrayActions actions)
        {
            _actions = actions;
            Forms.WindowsFormsSynchronizationContext.AutoInstall = false; // Avalonia runs the message loop
            using var stream = AssetLoader.Open(new Uri("avares://RojoManager/Assets/rojo.ico"));
            _icon = new Forms.NotifyIcon
            {
                Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
                Text = Summary(0), Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip(),
            };
            _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) _actions.Open(); };
            _icon.BalloonTipClicked += (_, _) => _actions.Open();
            _icon.ContextMenuStrip.Opening += (_, e) => { Fill(_icon.ContextMenuStrip.Items); e.Cancel = false; };
        }

        void Fill(Forms.ToolStripItemCollection items)
        {
            items.Clear();
            items.Add("Open Rojo Manager", null, (_, _) => _actions.Open());
            var active = _actions.Active();
            if (active.Count > 0) items.Add(new Forms.ToolStripSeparator());
            foreach (var s in active) items.Add($"Stop {s.Name.Replace("&", "&&")} ({s.Port})", null, async (_, _) => await s.StopAsync());
            items.Add(new Forms.ToolStripSeparator());
            items.Add(active.Count > 0 ? "Stop all and quit" : "Quit", null, async (_, _) => await _actions.Quit());
        }

        public void Notify(string title, string text, bool warning) =>
            _icon.ShowBalloonTip(5000, title, text, warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

        public void Refresh() => _icon.Text = Summary(_actions.Active().Count);

        public void Dispose() => _icon.Dispose();
    }
#else
    sealed class DesktopTray : ITray
    {
        readonly TrayIcon _icon;
        readonly TrayActions _actions;

        public DesktopTray(TrayActions actions)
        {
            _actions = actions;
            _icon = new TrayIcon { Icon = Prompt.Icon, IsVisible = true };
            _icon.Clicked += (_, _) => _actions.Open();
            Refresh();
            TrayIcon.SetIcons(Avalonia.Application.Current!, [_icon]); // it only appears once it belongs to the application
        }

        public void Refresh()
        {
            var active = _actions.Active();
            var menu = new NativeMenu();
            void Item(string text, Func<Task> click)
            {
                var item = new NativeMenuItem(text);
                item.Click += async (_, _) => await click();
                menu.Add(item);
            }
            Item("Open Rojo Manager", () => { _actions.Open(); return Task.CompletedTask; });
            if (active.Count > 0) menu.Add(new NativeMenuItemSeparator());
            foreach (var s in active) Item($"Stop {s.Name} ({s.Port})", s.StopAsync);
            menu.Add(new NativeMenuItemSeparator());
            Item(active.Count > 0 ? "Stop all and quit" : "Quit", _actions.Quit);
            _icon.Menu = menu;
            _icon.ToolTipText = Summary(active.Count);
        }

        public void Notify(string title, string text, bool warning)
        {
            if (Toolchain.FindOnPath("notify-send") is not { } send) return;
            try { using var p = Process.Start(new ProcessStartInfo(send, ["-a", "Rojo Manager", "-i", "rojo-manager", title, text]) { UseShellExecute = false }); }
            catch (System.ComponentModel.Win32Exception) { }
        }

        public void Dispose() => _icon.Dispose();
    }
#endif
}
