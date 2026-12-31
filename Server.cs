using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media;

namespace RojoManager;

public enum ServerState { Stopped, Starting, Running, Restarting, Failed, External }

/// <summary>One row in the manager: a project and the rojo process serving it. UI thread only.</summary>
public sealed class Server : INotifyPropertyChanged
{
    static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(2);
    const int MaxFailedRestarts = 5;

    CancellationTokenSource? _cts;
    Task _run = Task.CompletedTask;
    DateTime _since;
    readonly StringBuilder _log = new();

    public RojoProject? Project { get; private set; }
    public int? AltPort { get; set; }
    public int ExternalPid { get; init; }
    public string? FolderId { get; set; }

    public event Action<string>? LogAppended;
    public event Action<Server, string>? Crashed;
    public event PropertyChangedEventHandler? PropertyChanged;

    public Server(RojoProject project, int port, int? altPort = null)
    {
        Project = project;
        _name = project.Name;
        _port = port;
        AltPort = altPort;
    }

    /// <summary>A rojo that something else started, such as serve.bat in a terminal.</summary>
    public Server(int pid, int port)
    {
        ExternalPid = pid;
        _name = "Rojo";
        _port = port;
        _state = ServerState.External;
        _log.Append("This server was started outside Rojo Manager, so its output is in the terminal that runs it.\n" +
                    "Close it there, then serve the project from here to manage it.\n");
    }

    string _name; public string Name { get => _name; set => Set(ref _name, value); }
    int _port; public int Port { get => _port; private set => Set(ref _port, value); }
    int _studios; public int Studios { get => _studios; private set => Set(ref _studios, value); }
    int _restarts; public int Restarts { get => _restarts; private set => Set(ref _restarts, value); }
    ServerState _state; public ServerState State { get => _state; private set => Set(ref _state, value); }

    bool _pinned; public bool Pinned { get => _pinned; set { Set(ref _pinned, value); } }

    public bool IsExternal => State == ServerState.External;
    public bool IsActive => State is ServerState.Starting or ServerState.Running or ServerState.Restarting;
    public bool CanStart => !IsActive && !IsExternal;
    public string Location => Project is null ? $"Process {ExternalPid}" : Project.Folder;
    public string Url => $"http://localhost:{Port}/";
    public string Log => _log.ToString();

    public string Status
    {
        get
        {
            var studio = Studios switch { 0 => "Studio not connected", 1 => "Studio connected", var n => $"{n} Studios connected" };
            return State switch
            {
                ServerState.Running => $"Port {Port} · {studio}",
                ServerState.External => $"Port {Port} · started outside the manager",
                ServerState.Starting => $"Port {Port} · starting…",
                ServerState.Restarting => $"Port {Port} · crashed, restarting…",
                ServerState.Failed => $"Port {Port} · failed, see output",
                _ => $"Port {Port} · stopped",
            };
        }
    }

    public string Details
    {
        get
        {
            var text = Status;
            if (State == ServerState.Running)
            {
                var up = DateTime.Now - _since;
                text += up.TotalHours >= 1 ? $" · up {(int)up.TotalHours} h {up.Minutes} min" : up.TotalMinutes >= 1 ? $" · up {up.Minutes} min" : " · just started";
            }
            if (Restarts > 0) text += Restarts == 1 ? " · restarted once after a crash" : $" · restarted {Restarts} times after crashes";
            return text;
        }
    }

    public IBrush Dot => State switch
    {
        ServerState.Running or ServerState.External => Studios > 0 ? Brushes.LimeGreen : Brushes.DodgerBlue,
        ServerState.Starting or ServerState.Restarting => Brushes.Orange,
        ServerState.Failed => Brushes.Crimson,
        _ => Brushes.Gray,
    };

    public void RefreshDetails() => Raise(nameof(Details));

    /// <summary>Starts serving, moving to the new port if it was already being served.</summary>
    public async Task StartAsync(int port)
    {
        if (Project is null) return;
        await StopAsync();
        _log.Clear(); // restarts after a crash keep the output, as it says what went wrong
        Project = RojoProject.Load(Project.File);
        Name = Project.Name;
        Port = port;
        Restarts = 0;
        _cts = new CancellationTokenSource();
        _run = RunAsync(_cts.Token);
    }

    /// <summary>Follows the project to where its folder was moved.</summary>
    public async Task MoveAsync(RojoProject project)
    {
        var wasActive = IsActive;
        if (wasActive) await StopAsync();
        Project = project;
        Name = project.Name;
        Raise(nameof(Location));
        Write($"The project moved to {project.Folder}");
        if (wasActive) await StartAsync(Port);
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        await _run;
    }

    async Task RunAsync(CancellationToken stop)
    {
        var failed = 0;
        while (true)
        {
            State = ServerState.Starting;
            var (listened, exit) = await RunOnceAsync(stop);
            Studios = 0;
            if (stop.IsCancellationRequested) break;

            // Same job as the loop in serve.bat (Rojo can panic on quick create+remove, rojo-rbx/rojo#1315),
            // but a server that never came up has a real problem, so that is shown instead of retried.
            failed = listened ? 0 : failed + 1;
            if (exit is null || (!listened && Restarts == 0) || failed >= MaxFailedRestarts)
            {
                Write("Rojo could not serve this project. Fix the problem above, then press Start.");
                State = ServerState.Failed;
                return;
            }

            State = ServerState.Restarting;
            Write($"Rojo stopped (exit code {exit}). Restarting in {RestartDelay.TotalSeconds:0} seconds…");
            if (listened) Crashed?.Invoke(this, "Rojo crashed and is restarting. Reconnect the Studio plugin if it doesn't reconnect by itself.");
            try { await Task.Delay(RestartDelay, stop); } catch (OperationCanceledException) { break; }
            Restarts++;
        }
        Write("Stopped.");
        State = ServerState.Stopped;
    }

    async Task<(bool Listened, int? Exit)> RunOnceAsync(CancellationToken stop)
    {
        if (!File.Exists(Project!.File))
        {
            Write($"{Project.File} is missing. If the project moved, remove it from the list and add it again.");
            return (false, null);
        }
        if (Project.ResolveRojo() is not var (exe, note))
        {
            Write("Rojo isn't installed. Reopen Rojo Manager to install it.");
            return (false, null);
        }
        Write($"Serving {Project.File} on port {Port} with {note}");

        var info = new ProcessStartInfo(ServerJob.Launcher ?? exe)
        {
            WorkingDirectory = Project.Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            // -v is what makes Rojo report sync sessions opening and closing.
        };
        if (ServerJob.Launcher is not null) foreach (var a in (string[])["--pdeathsig", "KILL", "--", exe]) info.ArgumentList.Add(a);
        foreach (var a in (string[])["serve", Project.File, "--port", Port.ToString(), "--color", "never", "-v"]) info.ArgumentList.Add(a);
        using var process = new Process { StartInfo = info };
        var listened = false;
        var ui = SynchronizationContext.Current!;
        void OnLine(object _, DataReceivedEventArgs e)
        {
            if (e.Data is not { } raw) return;
            ui.Post(_ =>
            {
                var line = Regex.Replace(raw, @"\x1b\[[0-9;]*m", "").TrimEnd();
                TrackStudio(line);
                if (line.Length > 0 && !line.StartsWith("[DEBUG ") && !line.StartsWith("[TRACE ")) Append(line);
                if (listened || !line.Contains("server listening")) return;
                listened = true;
                _since = DateTime.Now;
                if (!stop.IsCancellationRequested) State = ServerState.Running;
            }, null);
        }
        process.OutputDataReceived += OnLine;
        process.ErrorDataReceived += OnLine;

        try
        {
            process.Start();
            ServerJob.Add(process);
        }
        catch (Win32Exception e)
        {
            Write($"Couldn't start {exe}: {e.Message}");
            try { process.Kill(true); } catch (Exception x) when (x is InvalidOperationException or Win32Exception) { }
            return (false, null);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using (stop.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { }
        }))
            await process.WaitForExitAsync();
        await Task.Yield(); // let the last posted lines land before the result is reported
        return (listened, process.ExitCode);
    }

    /// <summary>
    /// Counts live sync sessions. Open connections alone would mislead: the Studio plugin's sync
    /// reminder keeps one to the default port without being connected.
    /// </summary>
    void TrackStudio(string line)
    {
        if (!line.Contains("WebSocket")) return;
        if (line.Contains("subscription established")) { Studios++; Write("Studio connected."); }
        else if (Studios > 0 && (line.Contains("closed") || line.Contains("WebSocket error") || line.Contains("stream ended") || line.Contains("queue disconnected")))
        {
            Studios--;
            Write("Studio disconnected.");
        }
    }

    void Write(string text) => Append($"[{DateTime.Now:HH:mm:ss}] {text}");

    void Append(string line)
    {
        if (_log.Length > 400_000) _log.Remove(0, 200_000);
        _log.Append(line).Append('\n');
        LogAppended?.Invoke(line + "\n");
    }

    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
        foreach (var n in new[] { nameof(Status), nameof(Details), nameof(Dot), nameof(IsActive), nameof(CanStart), nameof(Location) }) Raise(n);
    }

    void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
