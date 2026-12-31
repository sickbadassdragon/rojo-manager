using System.Collections.ObjectModel;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RojoManager;

public partial class MainWindow : Window
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    readonly ObservableCollection<Server> _servers = [];
    readonly Settings _settings = Settings.Load();
    readonly ITray _tray;
    readonly SemaphoreSlim _requests = new(1, 1); // one prompt at a time when several folders are served at once
    Server? _shown;
    bool _quitting;
    DateTime _checked;

    Server? Selected => List.SelectedItem as Server;

    public MainWindow()
    {
        InitializeComponent();
        Icon = Prompt.Icon;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        // Windows 11 draws its own backdrop behind the window; elsewhere the theme's colour stays.
        TransparencyLevelHint = [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None];
        foreach (var saved in _settings.Projects.Where(p => p.Pinned ?? File.Exists(p.File)))
            Add(new Server(RojoProject.Load(saved.File), saved.Port, saved.AltPort) { Pinned = true, FolderId = saved.FolderId });
        List.ItemsSource = _servers;
        _servers.CollectionChanged += (_, _) => UpdateButtons();

        _tray = Tray.Create(new TrayActions(ShowAndActivate, () => [.. _servers.Where(s => s.IsActive)], QuitAsync));

        if (_servers.Count > 0) List.SelectedIndex = 0;
        UpdateButtons();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Poll();
        timer.Start();
        Poll();
        _ = WatchFoldersAsync();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ActualTransparencyLevelProperty) return;
        if (ActualTransparencyLevel == WindowTransparencyLevel.Mica) Background = Brushes.Transparent;
        else ClearValue(BackgroundProperty);
    }

    // ---- requests from the context menu ----

    public async Task HandleAsync(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("serve" or "serve-port")) return;
        await ServeFolderAsync(args[1].Trim('"'), args[0] == "serve-port");
    }

    async Task ServeFolderAsync(string path, bool askPort)
    {
        await _requests.WaitAsync();
        try
        {
            var files = RojoProject.FindIn(path);
            if (files.Count == 0)
            {
                if (await Prompt.ChooseAsync(this, "Not a Rojo project", $"There is no default.project.json in {path} or the folders above it.", "Set up Rojo here") != 0
                    || await CreateProjectAsync(path, Path.GetFileName(Path.TrimEndingDirectorySeparator(path))) is not { } created) return;
                files = [created];
            }
            var file = files.Count == 1 ? files[0] : await Prompt.PickProjectAsync(this, files);
            if (file is null) return;

            var project = RojoProject.Load(file);
            var server = _servers.FirstOrDefault(s => SameFile(s.Project?.File, project.File));
            var port = project.DefaultPort;
            if (askPort)
            {
                if (await AskPortAsync(project, server ?? new Server(project, port, Remembered(project.File)?.AltPort)) is not { } chosen) return;
                port = chosen;
            }
            if (server is null) Add(server = new Server(project, port, Remembered(project.File)?.AltPort));
            List.SelectedItem = server;
            await ServeAsync(server, port, askPort);
        }
        finally { _requests.Release(); }
    }

    async Task<string?> CreateProjectAsync(string folder, string name)
    {
        if (NewProject.HasSource(folder) && await Prompt.ChooseAsync(this, "This folder already has source files",
                $"Files in {Path.Combine(folder, "src")} will be added to your place when you sync.", "Set up anyway") != 0) return null;
        try { return NewProject.Create(folder, name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await Prompt.TellAsync(this, "Couldn't create the project", e.Message);
            return null;
        }
    }

    /// <summary>Asks for a port, recommending the project's usual alternative or the next one that is free.</summary>
    async Task<int?> AskPortAsync(RojoProject project, Server? server, bool moving = false)
    {
        var usual = server?.AltPort ?? (project.DefaultPort == RojoProject.UsualAltPort ? RojoProject.RojoDefaultPort : RojoProject.UsualAltPort);
        var keep = !moving && server is { IsActive: true } && server.Port == usual;
        int[] except = moving ? [project.DefaultPort, server!.Port] : [project.DefaultPort];
        var recommended = keep ? usual : Tcp.NextFree(usual, except);
        return await Prompt.AskPortAsync(this, project.Name, recommended, port => UserOf(port, server));
    }

    /// <summary>What is using a port, ignoring the server that is about to move there itself.</summary>
    string? UserOf(int port, Server? except)
    {
        if (except is { IsActive: true } && except.Port == port) return null;
        if (_servers.FirstOrDefault(s => s != except && s.IsActive && s.Port == port) is { } mine) return mine.Name;
        if (Tcp.IsFree(port)) return null;
        var external = _servers.FirstOrDefault(s => s.IsExternal && s.Port == port);
        if (external is not null) return $"{external.Name} (started outside Rojo Manager)";
        return Tcp.OwnerName(port) is { } name ? name : "another program or reserved by the system";
    }

    async Task ServeAsync(Server server, int port, bool isAltPort = false)
    {
        if (server.IsActive && server.Port == port) return;
        if (UserOf(port, server) is { } user)
        {
            var free = Tcp.NextFree(port + 1);
            var mine = _servers.FirstOrDefault(s => s != server && s.IsActive && s.Port == port);
            var useFree = $"Use port {free}";
            if (mine is not null)
            {
                switch (await Prompt.ChooseAsync(this, $"Port {port} is in use", $"{user} is being served on it. You can serve {server.Name} on another port, or stop {user} first.",
                            useFree, $"Stop {Short(user)}"))
                {
                    case 0: port = free; isAltPort = true; break;
                    case 1: await mine.StopAsync(); break;
                    default: return;
                }
            }
            else if (await Prompt.ChooseAsync(this, $"Port {port} is in use", $"It is taken by {user}.", useFree) == 0) { port = free; isAltPort = true; }
            else return;
        }
        if (server.Project!.MissingVersion() is { } version
            && await Prompt.ChooseAsync(this, $"Install Rojo {version}?", $"{server.Name} uses Rojo {version}, which isn't installed. It will be downloaded from Rojo's official GitHub releases.", "Install") == 0)
            await Prompt.WorkAsync(this, $"Installing Rojo {version}", (progress, stop) => Toolchain.InstallRojoVersionAsync(version, progress, stop));
        if (isAltPort) server.AltPort = port;
        await server.StartAsync(port);
        Save();
    }

    static string Short(string name) => name.Length > 18 ? name[..17] + "…" : name;

    // ---- list ----

    void Add(Server server)
    {
        server.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Server.State)) { UpdateButtons(); _tray.Refresh(); } };
        server.Crashed += (s, text) => _tray.Notify(s.Name, text, warning: true);
        _servers.Add(server);
    }

    void Save()
    {
        var listed = _servers.Where(s => s.Project is not null)
            .Select(s => new SavedProject { File = s.Project!.File, Port = s.Port, AltPort = s.AltPort, Pinned = s.Pinned, FolderId = s.FolderId }).ToList();
        _settings.Projects = [.. listed, .. _settings.Projects.Where(p => p.Pinned == false && !listed.Any(l => SameFile(l.File, p.File)))];
        _settings.Save();
    }

    SavedProject? Remembered(string file) => _settings.Projects.FirstOrDefault(p => SameFile(p.File, file));

    static bool SameFile(string? a, string? b) => string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    void Poll()
    {
        // Rojo servers started by something else. Ports of our own active servers are never external.
        var ours = _servers.Where(s => s.IsActive).Select(s => s.Port).ToHashSet();
        var others = Tcp.ListenersOf("rojo").Where(r => !ours.Contains(r.Port)).ToList();
        foreach (var gone in _servers.Where(s => s.IsExternal && !others.Any(o => o.Pid == s.ExternalPid && o.Port == s.Port)).ToList())
            _servers.Remove(gone);
        foreach (var o in others.Where(o => !_servers.Any(s => s.IsExternal && s.ExternalPid == o.Pid && s.Port == o.Port)))
        {
            var server = new Server(o.Pid, o.Port);
            Add(server);
            _ = NameExternalAsync(server);
        }

        Selected?.RefreshDetails();
    }

    /// <summary>Follows projects whose folder was moved or renamed, and takes deleted ones off the list.</summary>
    async Task WatchFoldersAsync()
    {
        var missing = new HashSet<Server>(); // removed when still missing at the next look, as a folder can be about to be replaced
        while (!_quitting)
        {
            var changed = false;
            foreach (var s in _servers.Where(s => s.Project is not null).ToList())
            {
                var (project, known) = (s.Project!, s.FolderId);
                // Not on this thread, as a drive that has gone to sleep or is on the network can take a while.
                var (id, movedTo, gone) = await Task.Run(() =>
                {
                    if (Directory.Exists(project.Folder)) return (FolderId.Of(project.Folder) ?? known, null, false);
                    var found = known is null ? null : FolderId.Find(known, project.Folder);
                    return (known, found, found is null && FolderId.IsGone(project.Folder));
                });
                if (s.Project != project || !_servers.Contains(s)) continue; // changed in the meantime
                if (movedTo is not null)
                {
                    var file = Path.Combine(movedTo, Path.GetFileName(project.File));
                    if (_servers.Any(x => x != s && SameFile(x.Project?.File, file))) gone = true; // already added from there
                    else await s.MoveAsync(RojoProject.Load(file));
                }
                if (!gone) missing.Remove(s);
                else if (missing.Add(s) && movedTo is null) gone = false;
                else
                {
                    missing.Remove(s);
                    await s.StopAsync();
                    Remove(s);
                }
                changed |= gone || movedTo is not null || id != known;
                s.FolderId = id;
            }
            try { if (changed) Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // saved with the next change
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }

    void Remove(Server s)
    {
        _servers.Remove(s);
        _settings.Projects.RemoveAll(p => SameFile(p.File, s.Project?.File));
    }

    static async Task NameExternalAsync(Server server)
    {
        try { if (ProjectName(await Http.GetByteArrayAsync($"http://127.0.0.1:{server.Port}/api/rojo")) is { } name) server.Name = name; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
    }

    /// <summary>Reads projectName from Rojo's reply: MessagePack since 7.7, JSON before.</summary>
    static string? ProjectName(byte[] reply)
    {
        var key = "projectName"u8;
        var at = reply.AsSpan().IndexOf(key);
        if (at < 0) return null;
        var rest = reply.AsSpan(at + key.Length);
        if (rest.Length < 2) return null;
        if (rest[0] == '"')
        {
            rest = rest[(rest[1..].IndexOf((byte)'"') + 2)..];
            var end = rest.IndexOf((byte)'"');
            return end < 0 ? null : Encoding.UTF8.GetString(rest[..end]);
        }
        var (start, length) = rest[0] is >= 0xa0 and <= 0xbf ? (1, rest[0] & 0x1f) : rest[0] == 0xd9 ? (2, rest[1]) : (0, 0);
        return length == 0 || start + length > rest.Length ? null : Encoding.UTF8.GetString(rest.Slice(start, length));
    }

    void OnSelect(object? sender, RoutedEventArgs e)
    {
        if (_shown is not null) _shown.LogAppended -= OnLog;
        _shown = Selected;
        Detail.DataContext = _shown;
        Detail.IsVisible = _shown is not null;
        if (_shown is not null)
        {
            ShowLog(toEnd: true);
            _shown.LogAppended += OnLog;
        }
        UpdateButtons();
    }

    void OnLog(string text) => ShowLog(toEnd: Scroller is not { } s || s.Offset.Y + s.Viewport.Height >= s.Extent.Height - 4);

    ScrollViewer? Scroller => Output.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    /// <summary>Follows new output unless the user scrolled up to read.</summary>
    void ShowLog(bool toEnd)
    {
        var offset = Scroller?.Offset ?? default;
        Output.Text = _shown!.Log;
        Dispatcher.UIThread.Post(() =>
        {
            if (Scroller is not { } s) return;
            if (toEnd) s.ScrollToEnd();
            else s.Offset = offset;
        }, DispatcherPriority.Background);
    }

    void UpdateButtons()
    {
        Empty.IsVisible = _servers.Count == 0;
        StopAll.IsEnabled = _servers.Any(s => s.IsActive);
        if (Selected is not { } s) return;
        StartButton.IsVisible = s.CanStart;
        StopButton.IsVisible = RestartButton.IsVisible = s.IsActive;
        PinButton.IsVisible = PortButton.IsVisible = FolderButton.IsVisible = !s.IsExternal;
        WebButton.IsVisible = s.State is ServerState.Running or ServerState.External;
        RemoveButton.IsVisible = s.CanStart;
        PinButton.Content = s.Pinned ? "Unpin" : "Pin";
        ToolTip.SetTip(PinButton, s.Pinned ? "Stop keeping this project in the list" : "Keep this project in the list, even after restarts");
    }

    // ---- buttons ----

    async void OnStart(object? sender, RoutedEventArgs e) { if (Selected is { } s) await ServeAsync(s, s.Port); }
    async void OnStop(object? sender, RoutedEventArgs e) { if (Selected is { } s) await s.StopAsync(); }
    async void OnRestart(object? sender, RoutedEventArgs e) { if (Selected is { } s) await s.StartAsync(s.Port); }
    async void OnStopAll(object? sender, RoutedEventArgs e) => await StopAllAsync();
    async void OnListDoubleTapped(object? sender, TappedEventArgs e) { if (Selected is { CanStart: true } s) await ServeAsync(s, s.Port); }

    async void OnPort(object? sender, RoutedEventArgs e)
    {
        if (Selected is { Project: { } project } s && await AskPortAsync(project, s, moving: true) is { } port) await ServeAsync(s, port, isAltPort: true);
    }

    async void OnFolder(object? sender, RoutedEventArgs e)
    {
        if (Selected?.Project is { } p) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(p.Folder));
    }

    async void OnWeb(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } s) await Launcher.LaunchUriAsync(new Uri(s.Url));
    }

    void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { CanStart: true } s) return;
        Remove(s);
        Save();
    }

    /// <summary>Pinned projects sit at the top, in the order they were pinned.</summary>
    void OnPin(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { Project: not null } s) return;
        s.Pinned = !s.Pinned;
        _servers.Move(_servers.IndexOf(s), _servers.Count(x => x.Pinned && x != s));
        List.SelectedItem = s;
        UpdateButtons();
        Save();
    }

    async void OnPlugin(object? sender, RoutedEventArgs e)
    {
        PluginButton.IsEnabled = false;
        try
        {
            var (changed, before, after) = await StudioPlugin.UpdateAsync();
            PluginButton.Content = "Install Rojo plugin";
            if (!changed)
            {
                await Prompt.TellAsync(this, "The Rojo plugin is up to date", $"Version {after.Version} is installed, and it's the newest.");
                return;
            }
            var text = before?.Version is { } old ? $"Updated from {old} to {after.Version}." : $"Installed version {after.Version}.";
            if (StudioPlugin.StudioIsRunning()) text += " Restart Roblox Studio to load it.";
            if (before?.Protocol is { } p && after.Protocol is { } q && p != q)
                text += "\n\nThis version can't connect to older Rojo servers. If a project won't connect, raise the Rojo version in its rokit.toml.";
            await Prompt.TellAsync(this, before is null ? "The Rojo plugin was installed" : "The Rojo plugin was updated", text);
        }
        catch (Exception x) when (GitHub.IsExpected(x))
        {
            await Prompt.TellAsync(this, "Couldn't install the Rojo plugin", GitHub.Explain(x));
        }
        finally { PluginButton.IsEnabled = true; }
    }

    async void OnSettings(object? sender, RoutedEventArgs e) => await AskOptionsAsync("Settings", null, Integration.InMenu, "Save", Uninstaller.CanRemove);

    /// <summary>Installers ask this themselves. Packages and copies run without installing can't, so it's asked at the first start.</summary>
    public async Task FinishSetupAsync()
    {
        if (_settings.SetUp || Integration.InMenu) return;
        _settings.SetUp = true;
        _settings.Save();
        await AskOptionsAsync("Welcome to Rojo Manager", "You can change these later in Settings.", true, "Continue");
    }

    async Task AskOptionsAsync(string title, string? text, bool menu, string accept, bool canUninstall = false)
    {
        var (wants, uninstall) = await Prompt.AskOptionsAsync(this, title, text, new(menu, Integration.AtStartup, _settings.CloseToTray), accept, canUninstall);
        if (uninstall)
        {
            await UninstallAsync();
            return;
        }
        if (wants is null) return;
        try
        {
            _settings.CloseToTray = wants.CloseToTray;
            _settings.Save();
            if (wants.Menu != Integration.InMenu) Integration.SetMenu(wants.Menu);
            if (wants.Startup != Integration.AtStartup) Integration.SetStartup(wants.Startup);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { await Prompt.TellAsync(this, "Couldn't save that", x.Message); }
    }

    async Task UninstallAsync()
    {
        if (Uninstaller.PackageCommand is { } command)
        {
            if (await Prompt.ChooseAsync(this, "Uninstall Rojo Manager", $"It was installed as a package, so removing it takes your password. Run this in a terminal:\n\n{command}", "Copy command") == 0
                && Clipboard is { } clipboard) await clipboard.SetTextAsync(command);
            return;
        }
        if (await Prompt.ChooseAsync(this, "Uninstall Rojo Manager?", Prompt.UninstallText, "Uninstall") != 0) return;
        try
        {
            await StopAllAsync();
            Uninstaller.Remove();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            await Prompt.TellAsync(this, "Couldn't uninstall Rojo Manager", e.Message);
            return;
        }
        if (OperatingSystem.IsWindows()) return; // its uninstaller closes this
        await Prompt.TellAsync(this, "Rojo Manager was removed", "Your project list is kept in the .rojo-manager folder in your home folder.");
        await QuitAsync();
    }

    async void OnNew(object? sender, RoutedEventArgs e)
    {
        var location = _settings.NewProjectLocation is { } last && Directory.Exists(last) ? last : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (await Prompt.AskNewProjectAsync(this, location) is not var (parent, name)) return;
        _settings.NewProjectLocation = parent;
        if (await CreateProjectAsync(Path.Combine(parent, name), name) is { } file) await ServeFolderAsync(file, false);
    }

    async void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (await Prompt.PickFolderAsync(this, "Choose a Rojo project folder") is { } folder) await ServeFolderAsync(folder, false);
    }

    void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        foreach (var path in paths.Where(p => Directory.Exists(p) || p.EndsWith(".project.json", StringComparison.OrdinalIgnoreCase)))
            await ServeFolderAsync(path, false);
    }

    // ---- newer versions ----

    async Task CheckForNewVersionsAsync()
    {
        // Looks again a day later, as the manager can stay in the tray for long.
        if (DateTime.UtcNow - _checked < TimeSpan.FromDays(1)) return;
        _checked = DateTime.UtcNow;
        if (await StudioPlugin.IsOutdatedAsync()) PluginButton.Content = "Update Rojo plugin";

        Version? newest;
        try { newest = await GitHub.LatestVersionAsync(Program.Repo); }
        catch (Exception e) when (GitHub.IsExpected(e)) { return; } // offline
        if (newest is null || !GitHub.IsNewer(newest, Program.Version) || _settings.NewVersionShown == newest.ToString()) return;

        await _requests.WaitAsync();
        try
        {
            while (OwnedWindows.Count > 0) await Task.Delay(300); // another question is open
            if (!IsVisible)
            {
                _checked = default; // closed in the meantime: tell the user when it's opened again
                return;
            }
            _settings.NewVersionShown = newest.ToString();
            _settings.Save();
            if (await Prompt.TellNewVersionAsync(this, $"You have version {Program.Version}, and {newest} is out."))
                await Launcher.LaunchUriAsync(new Uri($"https://github.com/{Program.Repo}/releases"));
        }
        finally { _requests.Release(); }
    }

    // ---- window and tray ----

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _ = CheckForNewVersionsAsync();
    }

    Task StopAllAsync() => Task.WhenAll(_servers.Where(s => s.IsActive).Select(s => s.StopAsync()));

    public async Task QuitAsync()
    {
        _quitting = true;
        await StopAllAsync();
        _tray.Dispose();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }

    /// <summary>Closing moves it to the tray, or quits if that's turned off in Settings.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_quitting || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown) return;
        e.Cancel = true;
        _ = CloseAsync();
    }

    async Task CloseAsync()
    {
        var serving = _servers.Any(s => s.IsActive);
        var hasTray = _settings.CloseToTray && await Tray.IsShownAsync();
        // Without a tray, only servers are worth staying for: the app would be running with nothing to show for it.
        if (!_settings.CloseToTray || (!hasTray && !serving))
        {
            await QuitAsync();
            return;
        }
        Hide();
        if (_settings.TrayHintShown) return;
        _settings.TrayHintShown = true;
        _settings.Save();
        _tray.Notify(serving ? "Rojo is still serving" : "Rojo Manager is still open", hasTray
            ? "It's in the system tray. Right-click its icon to quit, or turn this off in Settings."
            : "Open Rojo Manager again to stop servers. Closing it when nothing is running quits it.");
    }
}
