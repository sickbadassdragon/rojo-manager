using System.Text.Json;
using System.Text.RegularExpressions;

namespace RojoManager;

/// <summary>A Rojo project file on disk, and which rojo.exe should serve it.</summary>
public sealed record RojoProject(string File, string Name, int? ServePort)
{
    public const int RojoDefaultPort = 34872;
    public const int UsualAltPort = 42069;

    public string Folder => Path.GetDirectoryName(File)!;
    public int DefaultPort => ServePort ?? RojoDefaultPort;

    public static RojoProject Load(string file)
    {
        file = Path.GetFullPath(file);
        var name = Path.GetFileName(file);
        name = name.Equals("default.project.json", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(Path.GetDirectoryName(file)!)
            : name[..^".project.json".Length];
        int? port = null;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(file),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s) name = s;
            if (doc.RootElement.TryGetProperty("servePort", out var p) && p.TryGetInt32(out var v)) port = v;
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Rojo reports a broken project file far better than we could; let it.
        }
        return new RojoProject(file, name, port);
    }

    /// <summary>
    /// Project files a folder could mean: its default.project.json, else its other *.project.json,
    /// else the default.project.json of the nearest parent (right-clicking inside src/ and so on).
    /// </summary>
    public static List<string> FindIn(string path)
    {
        if (System.IO.File.Exists(path)) return [Path.GetFullPath(path)];
        if (!Directory.Exists(path)) return [];
        path = Path.GetFullPath(path);

        var main = Path.Combine(path, "default.project.json");
        if (System.IO.File.Exists(main)) return [main];

        var others = Directory.GetFiles(path, "*.project.json");
        if (others.Length > 0) return [.. others.Order(StringComparer.OrdinalIgnoreCase)];

        for (var dir = Directory.GetParent(path); dir is not null; dir = dir.Parent)
        {
            main = Path.Combine(dir.FullName, "default.project.json");
            if (System.IO.File.Exists(main)) return [main];
        }
        return [];
    }

    static readonly Regex ToolLine = new(
        @"^\s*rojo\s*=\s*""(?<owner>[^/""]+)/(?<repo>[^@""]+)@(?<version>[^""]+)""", RegexOptions.Multiline);

    /// <summary>The official Rojo version this project pins, if it isn't installed.</summary>
    public string? MissingVersion()
    {
        for (var d = new DirectoryInfo(Folder); d is not null; d = d.Parent)
            foreach (var manifest in new[] { "rokit.toml", "aftman.toml", "foreman.toml" })
            {
                var file = Path.Combine(d.FullName, manifest);
                if (!System.IO.File.Exists(file) || ToolLine.Match(System.IO.File.ReadAllText(file)) is not { Success: true } m) continue;
                var version = m.Groups["version"].Value;
                var official = $"{m.Groups["owner"].Value}/{m.Groups["repo"].Value}".Equals("rojo-rbx/rojo", StringComparison.OrdinalIgnoreCase);
                return official && Version.TryParse(version, out _)
                    && !System.IO.File.Exists(Toolchain.ToolPath("rojo-rbx", "rojo", version)) ? version : null;
            }
        return null;
    }

    /// <summary>
    /// The version pinned by the project's toolchain file. The exe is run directly when it is already
    /// installed, so there is no shim process in between; otherwise the rojo on PATH sorts it out.
    /// </summary>
    public (string Exe, string Note)? ResolveRojo()
    {
        var shim = Toolchain.FindOnPath("rojo");

        var dirs = new List<string>();
        for (var d = new DirectoryInfo(Folder); d is not null; d = d.Parent) dirs.Add(d.FullName);
        dirs.Add(Toolchain.Root);

        foreach (var dir in dirs)
            foreach (var manifest in new[] { "rokit.toml", "aftman.toml", "foreman.toml" })
            {
                var file = Path.Combine(dir, manifest);
                if (!System.IO.File.Exists(file)) continue;
                var text = System.IO.File.ReadAllText(file);
                var m = ToolLine.Match(text);
                if (m.Success)
                {
                    var version = m.Groups["version"].Value;
                    var exe = Toolchain.ToolPath(m.Groups["owner"].Value, m.Groups["repo"].Value, version);
                    if (System.IO.File.Exists(exe)) return (exe, $"Rojo {version} from {manifest}");
                    if (shim is not null) return (shim, $"Rojo {version} from {manifest}, through {shim}");
                }
                else if (shim is not null && Regex.IsMatch(text, @"^\s*rojo\s*=", RegexOptions.Multiline))
                    return (shim, $"version from {manifest}, through {shim}");
            }

        if (Toolchain.NewestInstalled() is { } newest)
            return (Toolchain.ToolPath("rojo-rbx", "rojo", Path.GetFileName(newest)), $"Rojo {Path.GetFileName(newest)}, the newest installed (this project pins no version)");
        return shim is null ? null : (shim, shim);
    }
}
