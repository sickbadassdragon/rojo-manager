using System.Diagnostics;

namespace RojoManager;

/// <summary>Removes this copy of the app from its Settings, in the way it was installed.</summary>
static class Uninstaller
{
    const string PackageFolder = "/opt/rojo-manager";

    static string Here => Path.GetDirectoryName(Environment.ProcessPath)!;

    /// <summary>The uninstaller that Inno Setup put next to the program.</summary>
    static string Windows => Path.Combine(Here, "unins000.exe");

    /// <summary>False for a copy that runs without being installed.</summary>
    public static bool CanRemove => OperatingSystem.IsWindows() ? File.Exists(Windows) : Here == PackageFolder || LinuxInstaller.InstalledIn == Here;

    /// <summary>The command that removes the .deb, which takes an administrator. Null for other installs.</summary>
    public static string? PackageCommand => !OperatingSystem.IsWindows() && Here == PackageFolder ? "sudo apt remove rojo-manager" : null;

    /// <summary>On Windows this only starts it: the uninstaller closes the app, then says when it's done.</summary>
    public static void Remove()
    {
        if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(Windows, "/SILENT /SUPPRESSMSGBOXES /TELL") { UseShellExecute = true, WorkingDirectory = Path.GetTempPath() })?.Dispose();
        else LinuxInstaller.Uninstall();
    }
}
