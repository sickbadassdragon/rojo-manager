using System.Text.Json;

namespace RojoManager;

public sealed class SavedProject
{
    public string File { get; set; } = "";
    public int Port { get; set; }
    public int? AltPort { get; set; }

    /// <summary>Finds the project's folder after it was moved or renamed. See FolderId.</summary>
    public string? FolderId { get; set; }

    /// <summary>Pinned projects are listed at every start; others are only kept for their alternative port.
    /// Null comes from before pinning existed, when every project was listed.</summary>
    public bool? Pinned { get; set; }
}

/// <summary>Known projects and which are pinned, kept in ~/.rojo-manager/settings.json.</summary>
public sealed class Settings
{
    public static readonly string Folder =
        Environment.GetEnvironmentVariable("ROJO_MANAGER_HOME") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".rojo-manager");
    static readonly string SettingsFile = Path.Combine(Folder, "settings.json");

    public List<SavedProject> Projects { get; set; } = [];
    public string? NewProjectLocation { get; set; }
    public bool TrayHintShown { get; set; }

    /// <summary>The right-click and startup choices were made, in an installer or at the first start.</summary>
    public bool SetUp { get; set; }

    /// <summary>The newest version of Rojo Manager the user was told about, so that each is only mentioned once.</summary>
    public string? NewVersionShown { get; set; }

    /// <summary>Closing the window keeps the app in the system tray, also when nothing is being served.</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Notes that the choices were made. The others are kept by the system, not here.</summary>
    public static void MarkSetUp(bool? closeToTray = null)
    {
        var settings = Load();
        settings.SetUp = true;
        settings.CloseToTray = closeToTray ?? settings.CloseToTray;
        settings.Save();
    }

    public static Settings Load()
    {
        Directory.CreateDirectory(Folder);
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) ?? new(); }
        catch (FileNotFoundException) { return new(); }
        catch (JsonException)
        {
            File.Copy(SettingsFile, SettingsFile + ".broken", true);
            return new();
        }
    }

    public void Save()
    {
        var temp = SettingsFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, SettingsFile, true);
    }
}
