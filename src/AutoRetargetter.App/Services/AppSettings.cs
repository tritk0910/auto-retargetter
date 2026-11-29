using System.IO;
using System.Text.Json;

namespace AutoRetargetter.App.Services;

/// <summary>Per-user application settings, persisted in %AppData%\AutoRetargetter\settings.json.</summary>
public sealed class AppSettings
{
    public const string DefaultSekiroFolder = @"C:\Program Files (x86)\Steam\steamapps\common\Sekiro";

    public string SekiroFolder { get; set; } = DefaultSekiroFolder;
    public string LastSourceFolder { get; set; }
    public string LastTargetFolder { get; set; }
    public string LastExportFolder { get; set; }
    public string LastBatchFolder { get; set; }
    public string LastProjectFolder { get; set; }
    public string LastPresetFolder { get; set; }
    public List<string> RecentProjects { get; set; } = new();

    // Window layout
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1600;
    public double WindowHeight { get; set; } = 950;
    public bool WindowMaximized { get; set; }
    public double LeftColumnWidth { get; set; } = 320;
    public double RightColumnWidth { get; set; } = 460;
    public double TimelineHeight { get; set; } = 110;
    public int RightTab { get; set; }

    // Viewport
    public bool ShowMesh { get; set; } = true;
    public bool ShowSkeleton { get; set; } = true;
    public bool ShowSource { get; set; }
    public bool ApplyRootMotion { get; set; } = true;
    public bool MirrorX { get; set; } = true;
    public bool ShowGrid { get; set; } = true;
    public bool ShowTextures { get; set; } = true;
    public bool FollowCamera { get; set; } = true;
    public bool PreviewExportOptions { get; set; } = true;
    public bool Loop { get; set; } = true;
    public double Speed { get; set; } = 1;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AutoRetargetter");
    public static string FilePath => Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch { /* corrupt settings: start fresh */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { /* not fatal */ }
    }

    public void AddRecent(string path)
    {
        RecentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, path);
        if (RecentProjects.Count > 10) RecentProjects.RemoveRange(10, RecentProjects.Count - 10);
    }

    /// <summary>Points the Oodle loader at the configured game folder and tries to load it.</summary>
    public void ApplyOodle()
    {
        try
        {
            Core.OodleLocator.SearchFolders.Clear();
            if (!string.IsNullOrWhiteSpace(SekiroFolder)) Core.OodleLocator.SearchFolders.Add(SekiroFolder);
            Core.OodleLocator.EnsureLoaded();
        }
        catch { }
    }

    public static string OodleStatus =>
        Core.OodleLocator.LoadedFrom != null ? "Oodle: " + Path.GetFileName(Core.OodleLocator.LoadedFrom) : "Oodle: not found (set Sekiro folder)";
}
