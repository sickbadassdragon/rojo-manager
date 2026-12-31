using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace RojoManager;

/// <summary>Kills every server if the manager itself dies, so none is left holding a port.</summary>
static class ServerJob
{
    static readonly IntPtr Handle = OperatingSystem.IsWindows() ? Create() : 0;

    /// <summary>On Linux the kernel does it, for processes started through setpriv (part of util-linux).</summary>
    public static readonly string? Launcher = OperatingSystem.IsLinux() ? Toolchain.FindOnPath("setpriv") : null;

    static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        var info = new ExtendedLimits { Basic = { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
        SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<ExtendedLimits>());
        return job;
    }

    public static void Add(Process p)
    {
        if (OperatingSystem.IsWindows() && !AssignProcessToJobObject(Handle, p.Handle) && !p.HasExited) throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong R1, R2, R3, R4, R5, R6;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32")] static extern bool SetInformationJobObject(IntPtr job, int cls, ref ExtendedLimits info, int size);
    [DllImport("kernel32", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}

public readonly record struct Listener(int Port, int Pid);

static class Tcp
{
    /// <summary>Ports that programs with this name listen on.</summary>
    public static List<Listener> ListenersOf(string program) => [.. (OperatingSystem.IsWindows()
        ? WindowsListeners().Where(l => string.Equals(ProcessName(l.Pid), program, StringComparison.OrdinalIgnoreCase))
        : LinuxListeners(pid => ProcessName(pid) == program)).Distinct()];

    /// <summary>Name of the program listening on a port, for messages.</summary>
    public static string? OwnerName(int port)
    {
        var owner = (OperatingSystem.IsWindows() ? WindowsListeners() : LinuxListeners(_ => true)).FirstOrDefault(l => l.Port == port);
        return owner.Pid == 0 ? null : ProcessName(owner.Pid);
    }

    /// <summary>Matches the sockets in /proc/net/tcp to the processes that hold them. Other users' processes can't be read.</summary>
    static List<Listener> LinuxListeners(Func<int, bool> wanted)
    {
        var ports = new Dictionary<string, int>();
        foreach (var table in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
        {
            if (!File.Exists(table)) continue;
            foreach (var line in File.ReadLines(table).Skip(1))
            {
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (f.Length > 9 && f[3] == "0A") ports[$"socket:[{f[9]}]"] = Convert.ToInt32(f[1][(f[1].LastIndexOf(':') + 1)..], 16);
            }
        }
        var found = new List<Listener>();
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), out var pid) || !wanted(pid)) continue;
            try
            {
                foreach (var fd in Directory.EnumerateFileSystemEntries(folder + "/fd"))
                    if (new FileInfo(fd).LinkTarget is { } target && ports.TryGetValue(target, out var port)) found.Add(new Listener(port, pid));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it ended, or belongs to someone else
        }
        return found;
    }

    /// <summary>IPv4 listeners with their owning process. Rojo listens on 127.0.0.1 by default.</summary>
    static List<Listener> WindowsListeners()
    {
        var rows = new List<Listener>();
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            size += 4096; // the table can grow between the two calls
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer, ref size, false, 2, 5, 0) != 0) continue;
                var count = Marshal.ReadInt32(buffer);
                for (var i = 0; i < count; i++)
                {
                    var row = buffer + 4 + i * 24;
                    if (Marshal.ReadInt32(row) == 2) rows.Add(new Listener(Port(row + 8), Marshal.ReadInt32(row + 20)));
                }
                break;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return rows;

        static int Port(IntPtr p) => (Marshal.ReadByte(p) << 8) | Marshal.ReadByte(p + 1);
    }

    /// <summary>
    /// True if Rojo could listen on the port. Binding it also catches ports the system keeps for
    /// itself, which no program shows up as using.
    /// </summary>
    public static bool IsFree(int port)
    {
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(e => e.Port == port && !e.Address.Equals(IPAddress.IPv6Loopback))) return false;
        try
        {
            using var probe = new TcpListener(IPAddress.Loopback, port);
            if (OperatingSystem.IsWindows()) probe.ExclusiveAddressUse = true;
            probe.Start();
            return true;
        }
        catch (SocketException) { return false; }
    }

    /// <summary>The first free port from the given one up, wrapping round to 1024 (lower ones are for system services).</summary>
    public static int NextFree(int from, params int[] except)
    {
        from = Math.Clamp(from, 1024, 65535);
        for (var port = from; port <= 65535; port++) if (!except.Contains(port) && IsFree(port)) return port;
        for (var port = 1024; port < from; port++) if (!except.Contains(port) && IsFree(port)) return port;
        return from;
    }

    public static string? ProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    [DllImport("iphlpapi")]
    static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int cls, int reserved);
}
