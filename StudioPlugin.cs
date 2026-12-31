using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace RojoManager;

/// <summary>Installs the newest Rojo plugin into Studio, in the same file `rojo plugin install` uses.</summary>
static class StudioPlugin
{
    /// <summary>
    /// Studio's plugin file. On Linux, Studio runs through Vinegar, which keeps a Windows folder tree
    /// of its own, in a different place when it was installed from Flathub.
    /// </summary>
    static string FindPluginFile()
    {
        const string Name = "RojoManagedPlugin.rbxm";
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Plugins", Name);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var data in new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.Combine(home, ".var/app/org.vinegarhq.Vinegar/data") })
        {
            var users = Path.Combine(data, "vinegar/prefixes/studio/drive_c/users");
            if (!Directory.Exists(users)) continue;
            foreach (var user in Directory.GetDirectories(users))
                if (Path.Combine(user, "AppData/Local/Roblox") is var roblox && Directory.Exists(roblox)) return Path.Combine(roblox, "Plugins", Name);
        }
        throw new InvalidDataException("Roblox Studio wasn't found. On Linux it runs through Vinegar: install that, open Studio once, then try again.");
    }

    /// <summary>What an rbxm says about itself. The protocol must match the server's for the plugin to connect.</summary>
    public sealed record Info(Version? Version, int? Protocol);

    public sealed record Result(bool Changed, Info? Before, Info After);

    public static async Task<Result> UpdateAsync()
    {
        var pluginFile = FindPluginFile();
        var before = File.Exists(pluginFile) ? Read(await File.ReadAllBytesAsync(pluginFile)) : null;

        var release = await GitHub.LatestAsync("rojo-rbx/rojo");
        if (before?.Version >= release.Version) return new Result(false, before, before!);
        var bytes = await GitHub.DownloadAsync(release, name => name == "Rojo.rbxm");
        var after = Read(bytes);
        if (after.Version != release.Version) throw new InvalidDataException("The downloaded file isn't the expected plugin. Nothing was changed.");

        Directory.CreateDirectory(Path.GetDirectoryName(pluginFile)!);
        var temp = Path.Combine(Settings.Folder, "plugin.download");
        await File.WriteAllBytesAsync(temp, bytes);
        File.Move(temp, pluginFile, true);
        return new Result(true, before, after);
    }

    /// <summary>Whether a plugin is installed and there is a newer one. Quietly false when that can't be found out.</summary>
    public static async Task<bool> IsOutdatedAsync()
    {
        try
        {
            var pluginFile = FindPluginFile();
            if (!File.Exists(pluginFile)) return false;
            var installed = Read(await File.ReadAllBytesAsync(pluginFile)).Version;
            return await GitHub.LatestVersionAsync("rojo-rbx/rojo") is { } newest && (installed is null || GitHub.IsNewer(newest, installed));
        }
        catch (Exception e) when (GitHub.IsExpected(e)) { return false; }
    }

    public static bool StudioIsRunning()
    {
        var name = OperatingSystem.IsWindows() ? "RobloxStudioBeta" : "RobloxStudioBet"; // Linux keeps 15 letters
        var studios = Process.GetProcesses();
        var running = studios.Any(p => { try { return p.ProcessName.StartsWith(name, StringComparison.OrdinalIgnoreCase); } catch (InvalidOperationException) { return false; } });
        foreach (var p in studios) p.Dispose();
        return running;
    }

    /// <summary>Reads the Version value and the Config script's protocolVersion out of a binary model.</summary>
    public static Info Read(byte[] model)
    {
        try
        {
            var data = model.AsSpan();
            if (!data.StartsWith("<roblox!"u8)) return new Info(null, null);
            Dictionary<int, List<string>> names = [], values = [], sources = [];
            for (var at = 32; at + 16 <= data.Length;)
            {
                var kind = data.Slice(at, 4);
                var packed = BinaryPrimitives.ReadInt32LittleEndian(data[(at + 4)..]);
                var size = BinaryPrimitives.ReadInt32LittleEndian(data[(at + 8)..]);
                var body = data.Slice(at + 16, packed == 0 ? size : packed);
                at += 16 + body.Length;
                if (!kind.SequenceEqual("PROP"u8)) continue;

                var chunk = packed == 0 ? body : Lz4(body, size);
                var type = BinaryPrimitives.ReadInt32LittleEndian(chunk);
                var pos = 4;
                var property = Text(chunk, ref pos);
                var into = property switch { "Name" => names, "Value" => values, "Source" => sources, _ => null };
                if (into is null || chunk[pos++] != 1) continue; // 1 = string
                var list = into[type] = [];
                while (pos < chunk.Length) list.Add(Text(chunk, ref pos));
            }
            string? Find(Dictionary<int, List<string>> from, string name) => names
                .Where(n => from.ContainsKey(n.Key))
                .SelectMany(n => n.Value.Zip(from[n.Key]))
                .Where(p => p.First == name).Select(p => p.Second)
                .FirstOrDefault(v => name != "Config" || v.Contains("protocolVersion"));
            Version.TryParse(Find(values, "Version")?.Trim(), out var version);
            var protocol = Regex.Match(Find(sources, "Config") ?? "", @"protocolVersion\s*=\s*(\d+)");
            return new Info(version, protocol.Success ? int.Parse(protocol.Groups[1].Value) : null);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException)
        {
            return new Info(null, null); // unreadable: treated as an unknown version, so it gets replaced
        }
    }

    static string Text(ReadOnlySpan<byte> data, ref int at)
    {
        var length = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
        var text = Encoding.UTF8.GetString(data.Slice(at + 4, length));
        at += 4 + length;
        return text;
    }

    static byte[] Lz4(ReadOnlySpan<byte> packed, int size)
    {
        if (packed.StartsWith((ReadOnlySpan<byte>)[0x28, 0xb5, 0x2f, 0xfd])) throw new InvalidDataException("Zstandard chunk");
        var output = new byte[size];
        int from = 0, to = 0;
        while (from < packed.Length)
        {
            var token = packed[from++];
            var literals = Length(token >> 4, packed, ref from);
            packed.Slice(from, literals).CopyTo(output.AsSpan(to));
            from += literals;
            to += literals;
            if (from >= packed.Length) break;
            var back = packed[from] | packed[from + 1] << 8;
            from += 2;
            for (var n = Length(token & 15, packed, ref from) + 4; n > 0; n--, to++) output[to] = output[to - back];
        }
        return output;

        static int Length(int start, ReadOnlySpan<byte> data, ref int at)
        {
            if (start < 15) return start;
            byte more;
            do start += more = data[at++]; while (more == 255);
            return start;
        }
    }
}
