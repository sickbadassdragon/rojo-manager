using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RojoManager;

/// <summary>Finds Rokit and Rojo on this PC, and installs them when asked to.</summary>
static class Toolchain
{
    const string RojoTool = "rojo-rbx/rojo";
    static readonly string Exe = OperatingSystem.IsWindows() ? ".exe" : "";

    public static readonly string Root = Environment.GetEnvironmentVariable("ROKIT_ROOT") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".rokit");
    public static readonly string Storage = Path.Combine(Root, "tool-storage");
    static readonly string Bin = Path.Combine(Root, "bin");

    // Tests point this at a scratch key so that they leave the real PATH alone.
    static readonly string EnvironmentKey = Environment.GetEnvironmentVariable("ROJO_MANAGER_ENVIRONMENT_KEY") ?? "Environment";

    public static string? Rokit => new[] { Path.Combine(Bin, "rokit" + Exe), FindOnPath("rokit") }.FirstOrDefault(File.Exists);

    /// <summary>A rojo.exe outside Rokit. Rokit's own is only a launcher, which is no use without a version behind it.</summary>
    static string? StandaloneRojo => FindOnPath("rojo") is { } exe && !SameFolder(Path.GetDirectoryName(exe)!, Bin) ? exe : null;

    /// <summary>Where Rokit keeps one version of a tool.</summary>
    public static string ToolPath(string owner, string repo, string version) =>
        Path.Combine(Storage, owner.ToLowerInvariant(), repo.ToLowerInvariant(), version, "rojo" + Exe);

    public static bool HasRojo => NewestInstalled() is not null || StandaloneRojo is not null;

    /// <summary>Folder of the newest Rojo that Rokit has installed; its name is the version.</summary>
    public static string? NewestInstalled()
    {
        var root = Path.Combine(Storage, "rojo-rbx", "rojo");
        return !Directory.Exists(root) ? null : Directory.GetDirectories(root)
            .Where(d => Version.TryParse(Path.GetFileName(d), out _) && File.Exists(Path.Combine(d, "rojo" + Exe)))
            .MaxBy(d => Version.Parse(Path.GetFileName(d)));
    }

    public static string? FindOnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => { try { return Path.Combine(p.Trim('"', ' '), program + Exe); } catch (ArgumentException) { return ""; } })
            .FirstOrDefault(File.Exists);

    /// <summary>Installs Rokit if needed, then the newest Rojo as the one used outside projects.</summary>
    public static async Task InstallRojoAsync(IProgress<string> progress, CancellationToken stop)
    {
        if (Rokit is null) await InstallRokitAsync(progress, stop);
        progress.Report("Installing Rojo");
        await RunRokitAsync(Path.GetTempPath(), stop, "trust", RojoTool);
        await RunRokitAsync(Path.GetTempPath(), stop, "add", "--global", "--force", RojoTool);
        if (NewestInstalled() is null) throw new InvalidDataException("Rokit finished, but Rojo still isn't there.");
    }

    /// <summary>Installs one more version for a project that pins it, leaving the global version as it is.</summary>
    public static async Task InstallRojoVersionAsync(string version, IProgress<string> progress, CancellationToken stop)
    {
        if (Rokit is null) await InstallRokitAsync(progress, stop);
        progress.Report($"Installing Rojo {version}");
        var temp = Directory.CreateTempSubdirectory("rojo-manager-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(temp.FullName, "rokit.toml"), $"[tools]\nrojo = \"{RojoTool}@{version}\"\n", stop);
            await RunRokitAsync(temp.FullName, stop, "trust", RojoTool);
            await RunRokitAsync(temp.FullName, stop, "install");
        }
        finally { temp.Delete(true); }
        if (!File.Exists(ToolPath("rojo-rbx", "rojo", version)))
            throw new InvalidDataException($"Rokit finished, but Rojo {version} still isn't there.");
    }

    /// <summary>
    /// Puts Rokit in its bin folder and that folder on the user's PATH. `rokit self-install` does the same,
    /// but on Windows it rewrites PATH as plain text, which breaks entries such as %USERPROFILE%\...
    /// </summary>
    static async Task InstallRokitAsync(IProgress<string> progress, CancellationToken stop)
    {
        progress.Report("Downloading Rokit");
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";
        var release = await GitHub.LatestAsync("rojo-rbx/rokit", stop);
        var zip = await GitHub.DownloadAsync(release, name => name.EndsWith($"-{(OperatingSystem.IsWindows() ? "windows" : "linux")}-{arch}.zip"), stop);

        using var archive = new ZipArchive(new MemoryStream(zip));
        var entry = archive.GetEntry("rokit" + Exe) ?? throw new InvalidDataException("The Rokit download has no program in it.");
        Directory.CreateDirectory(Bin);
        var rokit = Path.Combine(Bin, "rokit" + Exe);
        entry.ExtractToFile(rokit, true);
        if (OperatingSystem.IsWindows())
        {
            AddToPath(Bin);
            return;
        }
        File.SetUnixFileMode(rokit, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        await RunRokitAsync(Path.GetTempPath(), stop, "self-install");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static void AddToPath(string folder)
    {
        using var key = Registry.CurrentUser.CreateSubKey(EnvironmentKey);
        var path = key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        if (path.Split(';').Any(p => SameFolder(Environment.ExpandEnvironmentVariables(p), folder))) return;
        var kind = path.Length > 0 ? key.GetValueKind("Path") : RegistryValueKind.ExpandString;
        key.SetValue("Path", path.Length == 0 ? folder : $"{path.TrimEnd(';')};{folder}", kind);
        // Tells Explorer, so terminals opened from now on see it.
        SendMessageTimeout(0xffff, 0x1a, 0, "Environment", 2, 2000, out _);
    }

    static bool SameFolder(string a, string b)
    {
        static string Clean(string p) => p.Trim('"', ' ').Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
        return Clean(a).Equals(Clean(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    static async Task RunRokitAsync(string folder, CancellationToken stop, params string[] args)
    {
        var info = new ProcessStartInfo(Rokit!, args)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try { await process.WaitForExitAsync(stop); }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            throw;
        }
        if (process.ExitCode == 0) return;
        var text = Regex.Replace($"{await errors}\n{await output}", @"\x1b\[[0-9;]*m", "").Trim();
        throw new InvalidDataException($"rokit {args[0]} failed: {(text.Length > 0 ? text : $"exit code {process.ExitCode}")}");
    }

    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern nint SendMessageTimeout(nint window, uint message, nint wide, string text, uint flags, uint timeout, out nint result);
}
