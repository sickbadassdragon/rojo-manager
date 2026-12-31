using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace RojoManager;

/// <summary>
/// The folder right-click entries and opening at startup, for this user only.
/// The installers use this too (RojoManager setup ...), so they and the settings always agree.
/// </summary>
static class Integration
{
    public const string ServeLabel = "Serve with Rojo", ServePortLabel = "Serve with Rojo on port";

    /// <summary>Sent at startup, so that the manager waits in the tray instead of opening its window.</summary>
    public const string Background = "--background";

    static string Exe => Environment.ProcessPath!;

    public static bool InMenu => OperatingSystem.IsWindows() ? WindowsIntegration.InMenu : LinuxIntegration.InMenu;
    public static bool AtStartup => OperatingSystem.IsWindows() ? WindowsIntegration.AtStartup : LinuxIntegration.AtStartup;

    public static void SetMenu(bool on, string? exe = null)
    {
        if (OperatingSystem.IsWindows()) WindowsIntegration.SetMenu(on, exe ?? Exe);
        else LinuxIntegration.SetMenu(on, exe ?? Exe);
    }

    public static void SetStartup(bool on, string? exe = null)
    {
        if (OperatingSystem.IsWindows()) WindowsIntegration.SetStartup(on, exe ?? Exe);
        else LinuxIntegration.SetStartup(on, exe ?? Exe);
    }

    /// <summary>What the user should know about the entries on this system, if anything.</summary>
    public static string? MenuHint => OperatingSystem.IsWindows() ? null : LinuxIntegration.MenuHint;
}

[SupportedOSPlatform("windows")]
static class WindowsIntegration
{
    // %1 is the clicked folder; %V is the open folder when its empty space is clicked.
    static readonly (string Key, string Path)[] Menus = [(@"Software\Classes\Directory\shell", "%1"), (@"Software\Classes\Directory\Background\shell", "%V")];
    static readonly (string Key, string Label, string Command)[] Verbs = [("RojoServe", Integration.ServeLabel, "serve"), ("RojoServePort", Integration.ServePortLabel, "serve-port")];
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Rojo Manager";
    // Task Manager's Startup page turns entries off here, leaving them in the Run key.
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static bool InMenu
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{Menus[0].Key}\{Verbs[0].Key}\command");
            return key is not null;
        }
    }

    public static void SetMenu(bool on, string exe)
    {
        foreach (var (menu, path) in Menus)
            foreach (var (verb, label, command) in Verbs)
            {
                Registry.CurrentUser.DeleteSubKeyTree($@"{menu}\{verb}", false);
                if (!on) continue;
                using var key = Registry.CurrentUser.CreateSubKey($@"{menu}\{verb}");
                key.SetValue(null, label);
                key.SetValue("Icon", $"\"{exe}\",0");
                using var run = key.CreateSubKey("command");
                run.SetValue(null, $"\"{exe}\" {command} \"{path}\"");
            }
    }

    public static bool AtStartup
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(RunName) is null) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return approved?.GetValue(RunName) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
        }
    }

    public static void SetStartup(bool on, string exe)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) run.SetValue(RunName, $"\"{exe}\" {Integration.Background}");
        else run.DeleteValue(RunName, false);
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
        approved?.DeleteValue(RunName, false);
    }
}

/// <summary>Every file manager has its own way to add entries; each is written, as several can be installed.</summary>
static class LinuxIntegration
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static readonly string Data = Folder("XDG_DATA_HOME", ".local/share");
    static readonly string Config = Folder("XDG_CONFIG_HOME", ".config");

    static readonly string Nemo = Path.Combine(Data, "nemo/actions");
    static readonly string Dolphin = Path.Combine(Data, "kio/servicemenus/rojo-manager.desktop");
    static readonly string NautilusExtension = Path.Combine(Data, "nautilus-python/extensions/rojo-manager.py");
    static readonly string NautilusScripts = Path.Combine(Data, "nautilus/scripts");
    static readonly string CajaScripts = Path.Combine(Config, "caja/scripts");
    static readonly string Thunar = Path.Combine(Config, "Thunar/uca.xml");
    static readonly string Autostart = Path.Combine(Config, "autostart/rojo-manager.desktop");
    static readonly (string Label, string Command)[] Entries = [(Integration.ServeLabel, "serve"), (Integration.ServePortLabel, "serve-port")];

    const UnixFileMode Runnable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    static string Folder(string variable, string fallback) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } set && Path.IsPathRooted(set) ? set : Path.Combine(Home, fallback);

    public static void Write(string file, string text, bool runnable = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        if (runnable && !OperatingSystem.IsWindows()) File.SetUnixFileMode(file, Runnable);
    }

    /// <summary>A path in quotes for the Exec line of a .desktop file, where % is special too.</summary>
    public static string Quote(string path) => "\"" + path.Replace(@"\", @"\\\\").Replace("\"", "\\\\\"").Replace("`", "\\\\`").Replace("$", "\\\\$").Replace("%", "%%") + "\"";

    /// <summary>The same for a shell script.</summary>
    static string ShellQuote(string path) => "'" + path.Replace("'", @"'\''") + "'";

    public static bool InMenu => File.Exists(Dolphin);

    public static bool AtStartup => File.Exists(Autostart);

    static bool NautilusHasPython => new[] { "/usr/lib", "/usr/lib64" }.Where(Directory.Exists)
        .SelectMany(lib => Directory.EnumerateDirectories(lib).Append(lib))
        .Select(lib => Path.Combine(lib, "nautilus")).Where(Directory.Exists)
        .SelectMany(n => Directory.EnumerateDirectories(n, "extensions-*"))
        .Any(e => File.Exists(Path.Combine(e, "libnautilus-python.so")));

    public static string? MenuHint => Toolchain.FindOnPath("nautilus") is null || NautilusHasPython ? null
        : "GNOME Files puts these under Scripts. To see them in the main menu, install nautilus-python (python3-nautilus on Ubuntu and Debian), then turn this off and on again.";

    public static void SetStartup(bool on, string exe)
    {
        if (on) Write(Autostart, $"""
            [Desktop Entry]
            Type=Application
            Name=Rojo Manager
            Exec={Quote(exe)} {Integration.Background}
            Icon=rojo-manager

            """);
        else if (AtStartup) File.Delete(Autostart);
    }

    public static void SetMenu(bool on, string exe)
    {
        if (Directory.Exists(Nemo)) foreach (var file in Directory.GetFiles(Nemo, "rojo-manager-*.nemo_action")) File.Delete(file);
        foreach (var file in new[] { Dolphin, NautilusExtension }) if (File.Exists(file)) File.Delete(file);
        foreach (var folder in new[] { NautilusScripts, CajaScripts })
            foreach (var (label, _) in Entries)
                if (Path.Combine(folder, label) is var script && File.Exists(script)) File.Delete(script);
        if (File.Exists(Thunar))
        {
            var text = File.ReadAllText(Thunar);
            if (WithoutEntries(text) is var clean && clean != text) File.WriteAllText(Thunar, clean);
        }
        if (!on) return;

        // Nemo (Cinnamon) lists these by file name: one pair for a clicked folder, one for the empty space of the open one.
        for (var i = 0; i < Entries.Length; i++)
        {
            var (label, command) = Entries[i];
            void Action(string name, string selection, string path, string extensions) => Write(Path.Combine(Nemo, $"rojo-manager-{i + 1}-{name}.nemo_action"), $"""
                [Nemo Action]
                Name={label}
                Comment=Rojo Manager
                Exec="{exe}" {command} {path}
                Icon-Name=rojo-manager
                Selection={selection}
                Extensions={extensions};
                Quote=double

                """);
            Action(command, "s", "%F", "dir");
            Action(command + "-here", "none", "%P", "any");
        }

        // Dolphin (KDE). Plasma only trusts menus that are executable.
        Write(Dolphin, $"""
            [Desktop Entry]
            Type=Service
            MimeType=inode/directory;
            Actions=serve;servePort;
            X-KDE-ServiceTypes=KonqPopupMenu/Plugin
            X-KDE-Priority=TopLevel

            [Desktop Action serve]
            Name={Integration.ServeLabel}
            Icon=rojo-manager
            Exec={Quote(exe)} serve %f

            [Desktop Action servePort]
            Name={Integration.ServePortLabel}
            Icon=rojo-manager
            Exec={Quote(exe)} serve-port %f

            """, runnable: true);

        // Files (GNOME) can show the entries directly if its Python support is installed. Without it, and in
        // Caja (MATE), they are under "Scripts".
        if (NautilusHasPython) Write(NautilusExtension, NautilusPython.Replace("@EXE@", exe.Replace(@"\", @"\\").Replace("\"", "\\\"")).Replace("\r", ""));
        foreach (var folder in NautilusHasPython ? new[] { CajaScripts } : [NautilusScripts, CajaScripts])
            foreach (var (label, command) in Entries)
                Write(Path.Combine(folder, label), $$$"""
                    #!/bin/sh
                    # Gets what was clicked, or nothing for the open folder, which is then where this runs.
                    picked=${NAUTILUS_SCRIPT_SELECTED_FILE_PATHS:-${CAJA_SCRIPT_SELECTED_FILE_PATHS:-}}
                    folder=$(printf '%s\n' "$picked" | head -n 1)
                    exec {{{ShellQuote(exe)}}} {{{command}}} "${folder:-$PWD}"

                    """.Replace("\r", ""), runnable: true);

        // Thunar (Xfce) keeps its entries in one file, which may hold the user's own.
        const string defaults = "/etc/xdg/Thunar/uca.xml";
        if (File.Exists(Thunar)) Write(Thunar, WithEntries(File.ReadAllText(Thunar), exe));
        else if (File.Exists(defaults)) Write(Thunar, WithEntries(File.ReadAllText(defaults), exe));
        else if (Toolchain.FindOnPath("thunar") is not null) Write(Thunar, WithEntries("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<actions>\n</actions>\n", exe));
    }

    /// <summary>Removes only the entries with this app's ids, leaving everything else exactly as it is.</summary>
    static string WithoutEntries(string xml)
    {
        const string open = "<action>", close = "</action>";
        for (var from = xml.IndexOf(open, StringComparison.Ordinal); from >= 0;)
        {
            var end = xml.IndexOf(close, from, StringComparison.Ordinal);
            if (end < 0) break;
            end += close.Length;
            if (xml[from..end].Contains("<unique-id>rojo-manager-"))
            {
                if (end < xml.Length && xml[end] == '\n') end++;
                xml = xml.Remove(from, end - from);
                end = from;
            }
            from = xml.IndexOf(open, end, StringComparison.Ordinal);
        }
        return xml;
    }

    static string WithEntries(string xml, string exe)
    {
        var at = xml.IndexOf("</actions>", StringComparison.Ordinal);
        if (at < 0) return xml;
        var path = System.Security.SecurityElement.Escape($"\"{exe}\"");
        var entries = string.Concat(Entries.Select(e => "<action>\n\t<icon>rojo-manager</icon>\n\t<name>" + e.Label + "</name>\n\t<unique-id>rojo-manager-" + e.Command
            + "</unique-id>\n\t<command>" + path + " " + e.Command + " %f</command>\n\t<description>Rojo Manager</description>\n\t<patterns>*</patterns>\n\t<directories/>\n</action>\n"));
        return xml.Insert(at, (at > 0 && xml[at - 1] != '\n' ? "\n" : "") + entries);
    }

    const string NautilusPython = """"
        # Adds the Rojo Manager entries to folders and to the empty space of an open folder.
        import os
        import subprocess
        from gi.repository import GObject, Nautilus

        EXE = "@EXE@"


        class RojoManagerMenu(GObject.GObject, Nautilus.MenuProvider):
            # Files can load this twice, the first time Python adds its cache folder beside it. Only one answers.
            active = None

            def _items(self, folder, where):
                RojoManagerMenu.active = RojoManagerMenu.active or self
                if RojoManagerMenu.active is not self:
                    return []
                path = folder.get_location().get_path() if folder.is_directory() else None
                if path is None or not os.path.exists(EXE):
                    return []
                items = []
                for command, label in (("serve", "Serve with Rojo"), ("serve-port", "Serve with Rojo on port")):
                    item = Nautilus.MenuItem(name=f"RojoManager::{where}-{command}", label=label, icon="rojo-manager")
                    item.connect("activate", lambda _, c=command: subprocess.Popen([EXE, c, path], start_new_session=True))
                    items.append(item)
                return items

            # Older versions of Files also pass their window first.
            def get_file_items(self, *args):
                return self._items(args[-1][0], "folder") if len(args[-1]) == 1 else []

            def get_background_items(self, *args):
                return self._items(args[-1], "here")

        """";
}
