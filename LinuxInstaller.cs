namespace RojoManager;

/// <summary>
/// Installs this program for one user, for Linux systems the .deb isn't made for. The download holds the program
/// and install.sh, which starts it with "install".
/// </summary>
static class LinuxInstaller
{
    public const string Help = """
        Usage: ./install.sh [options]
        Without options this opens the installer window.

          --location <folder>  where to install (default: ~/.local/share/rojo-manager)
          --menu on|off        add the folder right-click entries (default: on)
          --startup on|off     start Rojo Manager in the background when you log in (default: off)
          --tray on|off        keep running in the system tray when the window is closed (default: on)
          --yes                install with these options, without the window

        To remove it, right-click Rojo Manager in the applications menu, or run: RojoManager uninstall --yes
        """;

    static readonly string Launcher = Path.Combine(LinuxIntegration.Data, "applications/rojo-manager.desktop");
    static readonly string Icon = Path.Combine(LinuxIntegration.Data, "icons/hicolor/256x256/apps/rojo-manager.png");
    static readonly string[] Extras = ["LICENSE.txt", "THIRD-PARTY-NOTICES.txt"];
    const string Program = "RojoManager";

    public static string DefaultLocation => InstalledIn ?? Path.Combine(LinuxIntegration.Data, "rojo-manager");

    /// <summary>The folder it is installed in now, as noted in its launcher.</summary>
    public static string? InstalledIn
    {
        get
        {
            var folder = Note("X-RojoManager-Folder=");
            return folder is not null && Path.IsPathRooted(folder) ? folder : null;
        }
    }

    public static bool IsInstalled => InstalledIn is not null;

    /// <summary>The installed version, or null if that isn't known.</summary>
    public static Version? InstalledVersion => Version.TryParse(Note("X-RojoManager-Version="), out var version) ? version : null;

    static string? Note(string key) => File.Exists(Launcher) ? File.ReadLines(Launcher).FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal))?[key.Length..] : null;

    /// <summary>Why it can't be installed there, or null.</summary>
    public static string? Problem(string location) =>
        !Path.IsPathRooted(location) ? "Enter a full path, starting with /."
        : location.Contains('\n') || File.Exists(location) ? "That isn't a folder." : null;

    /// <summary>Returns the installed program.</summary>
    public static string Install(string location, Prompt.Options options)
    {
        location = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location));
        if (Problem(location) is { } problem) throw new IOException(problem);
        if (!RojoManager.Program.QuitRunning()) throw new IOException("Rojo Manager is running and didn't close. Close it, then try again.");

        var source = Environment.ProcessPath!;
        var exe = Path.Combine(location, Program);
        var before = InstalledIn;
        Directory.CreateDirectory(location);
        if (source != exe)
        {
            File.Copy(source, exe + ".new", true);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(exe + ".new", File.GetUnixFileMode(source) | UnixFileMode.UserExecute);
            File.Move(exe + ".new", exe, true);
            foreach (var extra in Extras)
                if (Path.Combine(Path.GetDirectoryName(source)!, extra) is var file && File.Exists(file)) File.Copy(file, Path.Combine(location, extra), true);
        }
        if (before is not null && before != location) RemoveFiles(before);

        Directory.CreateDirectory(Path.GetDirectoryName(Icon)!);
        using (var from = typeof(LinuxInstaller).Assembly.GetManifestResourceStream("icon.png")!)
        using (var to = File.Create(Icon)) from.CopyTo(to);
        LinuxIntegration.Write(Launcher, $"""
            [Desktop Entry]
            Type=Application
            Name=Rojo Manager
            Comment=Serve and manage Rojo projects
            Exec={LinuxIntegration.Quote(exe)}
            Icon=rojo-manager
            Categories=Development;
            StartupWMClass=RojoManager
            Actions=uninstall;
            X-RojoManager-Folder={location}
            X-RojoManager-Version={RojoManager.Program.Version}

            [Desktop Action uninstall]
            Name=Uninstall
            Exec={LinuxIntegration.Quote(exe)} uninstall

            """);
        Integration.SetMenu(options.Menu, exe);
        Integration.SetStartup(options.Startup, exe);
        Settings.MarkSetUp(options.CloseToTray);
        return exe;
    }

    public static void Uninstall()
    {
        if (!RojoManager.Program.QuitRunning()) throw new IOException("Rojo Manager is running and didn't close. Close it, then try again.");
        var folder = InstalledIn ?? throw new IOException("Rojo Manager wasn't installed with this installer. Remove it with your package manager.");
        Integration.SetMenu(false);
        Integration.SetStartup(false);
        File.Delete(Launcher);
        if (File.Exists(Icon)) File.Delete(Icon);
        RemoveFiles(folder);
    }

    /// <summary>Removes only what was installed: the folder was chosen by the user and may hold other things.</summary>
    static void RemoveFiles(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var name in Extras.Append(Program)) File.Delete(Path.Combine(folder, name));
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }
}
