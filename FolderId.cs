using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RojoManager;

/// <summary>
/// Follows folders that are moved or renamed. Windows gives each folder an ID that stays the same on its drive
/// and can open it from that, so nothing is searched. Linux only allows that to administrators.
/// </summary>
static class FolderId
{
    /// <summary>The folder's drive and ID, or null if it has none.</summary>
    public static string? Of(string folder)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var handle = Open(folder);
        return !handle.IsInvalid && GetFileInformationByHandleEx(handle, 18, out var id, Marshal.SizeOf<Id>()) ? $"{id.Drive:x16}{id.High:x16}{id.Low:x16}" : null;
    }

    /// <summary>Where the folder is now, or null if it was deleted or put in the Recycle Bin.</summary>
    public static string? Find(string id, string lastPath)
    {
        if (!OperatingSystem.IsWindows() || id.Length != 48) return null;
        const System.Globalization.NumberStyles hex = System.Globalization.NumberStyles.HexNumber;
        if (!ulong.TryParse(id[..16], hex, null, out var drive) || !ulong.TryParse(id[16..32], hex, null, out var high) || !ulong.TryParse(id[32..], hex, null, out var low)) return null;

        using var root = Open(Path.GetPathRoot(lastPath)!);
        if (root.IsInvalid || !GetFileInformationByHandleEx(root, 18, out var here, Marshal.SizeOf<Id>()) || here.Drive != drive) return null;
        var wanted = new Descriptor { Size = Marshal.SizeOf<Descriptor>(), Type = 2, High = high, Low = low };
        using var folder = OpenFileById(root, ref wanted, 0, FileShare.ReadWrite | FileShare.Delete, 0, BackupSemantics);
        if (folder.IsInvalid) return null;

        var text = new char[32768];
        var length = GetFinalPathNameByHandle(folder, text, text.Length, 0);
        if (length <= 0 || length >= text.Length) return null;
        var path = new string(text, 0, length);
        path = path.StartsWith(@"\\?\UNC\") ? @"\\" + path[8..] : path.StartsWith(@"\\?\") ? path[4..] : path;
        return path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    /// <summary>
    /// Whether a missing folder was really deleted. A drive that isn't connected takes its folders along, and they come back with it.
    /// </summary>
    public static bool IsGone(string folder)
    {
        if (Directory.Exists(folder)) return false;
        return OperatingSystem.IsWindows() ? Directory.Exists(Path.GetPathRoot(folder))
            : !new[] { "/mnt/", "/media/", "/run/media/" }.Any(folder.StartsWith);
    }

    const int BackupSemantics = 0x02000000; // needed to open folders

    static SafeFileHandle Open(string folder) => CreateFile(folder, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, BackupSemantics, 0);

    [StructLayout(LayoutKind.Sequential)] struct Id { public ulong Drive, High, Low; }
    [StructLayout(LayoutKind.Sequential)] struct Descriptor { public int Size, Type; public ulong High, Low; }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, int access, FileShare share, nint security, FileMode mode, int flags, nint template);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out Id id, int size);
    [DllImport("kernel32", SetLastError = true)] static extern SafeFileHandle OpenFileById(SafeFileHandle drive, ref Descriptor id, int access, FileShare share, nint security, int flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern int GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, int size, int flags);
}
