using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;

namespace RojoManager;

/// <summary>
/// RojoManager                     open the manager
/// RojoManager serve &lt;folder&gt;      serve on the project's default port
/// RojoManager serve-port &lt;folder&gt; ask for a port, then serve
/// RojoManager quit                close the running manager, stopping its servers
/// RojoManager setup --menu on|off --startup on|off --tray on|off   used by the installers
/// RojoManager install, uninstall  Linux without a package (see LinuxInstaller)
/// Only one manager runs; later launches hand their arguments to it.
/// </summary>
static class Program
{
    // One instance per settings folder, so a test copy can run beside the real one.
    static readonly string Pipe = "RojoManager-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Settings.Folder)))[..12];
    static FileStream? _lock;

    /// <summary>Set when a manager is running but didn't answer, so that this launch only says so.</summary>
    public static bool NotResponding { get; private set; }

    public const string Repo = "sickbadassdragon/rojo-manager";
    public static Version Version { get; } = Version.Parse(typeof(Program).Assembly.GetName().Version!.ToString(3));

    /// <summary>Lets the Windows installer see that a manager is running.</summary>
    static Mutex? _mark;

    [STAThread]
    public static int Main(string[] args)
    {
        Directory.CreateDirectory(Settings.Folder);
        try
        {
            if (RunCommand(args) is { } code) return code;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        if (!TakeLock())
        {
            if (Send(args)) return 0;
            NotResponding = !TakeLock();
        }
        if (OperatingSystem.IsWindows()) _mark = new Mutex(false, "RojoManager");
        return StartWindows(args);
    }

    static int StartWindows(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);

    /// <summary>Commands that don't open the manager. Null if there was none.</summary>
    static int? RunCommand(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var i ? i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{name} needs a value.") : null;
        bool? Switch(string name) => Value(name) switch { null => null, "on" => true, "off" => false, _ => throw new ArgumentException($"{name} is on or off.") };

        switch (args.FirstOrDefault())
        {
            case "quit":
                return QuitRunning() ? 0 : 1;
            case "setup":
                if (Switch("--menu") is { } menu) Integration.SetMenu(menu);
                if (Switch("--startup") is { } startup) Integration.SetStartup(startup);
                Settings.MarkSetUp(Switch("--tray"));
                return 0;
            case "install" or "uninstall" when OperatingSystem.IsLinux():
                if (args.Contains("--help"))
                {
                    Console.WriteLine(LinuxInstaller.Help);
                    return 0;
                }
                if (!args.Contains("--yes")) return StartWindows(args);
                if (args[0] == "uninstall")
                {
                    LinuxInstaller.Uninstall();
                    Console.WriteLine("Rojo Manager was removed. Your project list is kept in ~/.rojo-manager.");
                    return 0;
                }
                Console.WriteLine("Installed " + LinuxInstaller.Install(Value("--location") ?? LinuxInstaller.DefaultLocation, new(Switch("--menu") ?? true, Switch("--startup") ?? false, Switch("--tray") ?? true)));
                return 0;
            default:
                return null;
        }
    }

    /// <summary>Asks a running manager to stop its servers and close. True once none is running.</summary>
    public static bool QuitRunning()
    {
        if (_lock is not null) return true;
        bool Free()
        {
            if (!TakeLock()) return false;
            _lock!.Dispose();
            _lock = null;
            return true;
        }
        if (Free()) return true;
        if (!Send(["quit"])) return Free();
        for (var i = 0; i < 100; i++)
        {
            Thread.Sleep(100);
            if (Free()) return true;
        }
        return false;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect()
#if !WINDOWS
        .WithInterFont() // systems differ too much in what their default font is
#endif
        ;

    /// <summary>The lock goes away with the process, however it ends.</summary>
    static bool TakeLock()
    {
        try
        {
            _lock = new FileStream(Path.Combine(Settings.Folder, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
    }

    static bool Send(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(8000);
            // Explorer gave this process the right to take the foreground; pass it on.
            if (OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)) AllowSetForegroundWindow(pid);
            JsonSerializer.Serialize(pipe, args);
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Hands over the arguments of later launches, one at a time.</summary>
    public static async Task ListenAsync(Func<string[], Task> handle)
    {
        // The next pipe is opened before this one closes: Linux drops launches that are waiting when none is open.
        var pipe = Open();
        while (true)
        {
            try { await pipe.WaitForConnectionAsync(); }
            catch (IOException) // the other side went away while connecting
            {
                pipe.Dispose();
                pipe = Open();
                continue;
            }
            using var current = pipe;
            pipe = Open();
            try { await handle(await JsonSerializer.DeserializeAsync<string[]>(current) ?? []); }
            catch (Exception e) when (e is IOException or JsonException) { } // it ended before saying what it wanted
        }

        static NamedPipeServerStream Open() => new(Pipe, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    [DllImport("kernel32")] static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int pid);
    [DllImport("user32")] static extern bool AllowSetForegroundWindow(int pid);
}
