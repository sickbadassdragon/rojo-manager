using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RojoManager;

/// <summary>
/// Writes a project whose first sync leaves the place as it is. Each source folder is mapped onto the
/// service itself, so not even a container folder is created, and every service ignores instances
/// Rojo doesn't know about, so nothing already in the place is removed.
/// </summary>
static class NewProject
{
    static readonly string[][] Services =
    [
        ["ReplicatedFirst"], ["ReplicatedStorage"], ["ServerScriptService"], ["ServerStorage"], ["StarterGui"],
        ["StarterPlayer", "StarterCharacterScripts"], ["StarterPlayer", "StarterPlayerScripts"],
    ];

    static string SourceFolder(string[] service) => Path.Combine("src", service[^1]);

    /// <summary>True if the source folders already hold files, which a first sync would add to the place.</summary>
    public static bool HasSource(string folder) => Services
        .Select(s => Path.Combine(folder, SourceFolder(s)))
        .Any(d => Directory.Exists(d) && Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any(f => Path.GetFileName(f) != ".gitkeep"));

    /// <summary>Creates the project and returns its project file. Existing files are never overwritten.</summary>
    public static string Create(string folder, string name)
    {
        var project = Path.Combine(folder, "default.project.json");
        if (File.Exists(project)) throw new IOException($"{folder} already has a default.project.json.");

        var tree = new JsonObject { ["$className"] = "DataModel", ["$ignoreUnknownInstances"] = true };
        foreach (var service in Services)
        {
            var node = tree;
            foreach (var part in service)
            {
                if (node[part] is not JsonObject child)
                    node[part] = child = new JsonObject { ["$className"] = part, ["$ignoreUnknownInstances"] = true };
                node = child;
            }
            node["$path"] = SourceFolder(service).Replace('\\', '/');

            var source = Path.Combine(folder, SourceFolder(service));
            Directory.CreateDirectory(source);
            // Git drops empty folders, and Rojo refuses to serve when a mapped one is missing.
            if (!Directory.EnumerateFileSystemEntries(source).Any()) File.WriteAllText(Path.Combine(source, ".gitkeep"), "");
        }

        var toolchain = Path.Combine(folder, "rokit.toml");
        if (!File.Exists(toolchain) && Toolchain.NewestInstalled() is { } newest)
            File.WriteAllText(toolchain, $"[tools]\nrojo = \"rojo-rbx/rojo@{Path.GetFileName(newest)}\"\n");

        var json = new JsonObject { ["name"] = name, ["tree"] = tree };
        File.WriteAllText(project, json.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n");
        return project;
    }
}
