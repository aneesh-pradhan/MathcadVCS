using System.Text.Json;
using System.Text.Json.Serialization;

namespace MathcadVCS.Core;

/// <summary>How an automatic or manual snapshot is taken.</summary>
public enum SnapshotMethod
{
    /// <summary>Save a full copy, but take a save-free snapshot while the sheet has equation errors (or if saving fails).</summary>
    Auto,
    /// <summary>Always save a full copy through Mathcad (captures everything; clears Mathcad's unsaved-changes flag).</summary>
    SaveCopy,
    /// <summary>Never ask Mathcad to save: equations are read live, text/plots/images come from the newest stored version.</summary>
    SaveFree,
}

public sealed class AppSettings
{
    /// <summary>How often to check Mathcad for open worksheets and saved files.</summary>
    public int PollSeconds { get; set; } = 5;

    /// <summary>Minimum time between automatic snapshots of a worksheet that has unsaved changes.</summary>
    public int AutoSnapshotSeconds { get; set; } = 120;

    /// <summary>Automatic snapshots kept per worksheet (user saves are always kept).</summary>
    public int MaxVersionsPerFile { get; set; } = 2000;

    public bool AutoSnapshotPaused { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<SnapshotMethod>))]
    public SnapshotMethod SnapshotMethod { get; set; } = SnapshotMethod.Auto;

    /// <summary>Show a warning (and take an immediate snapshot) when an equation error appears in an open sheet.</summary>
    public bool WarnOnEquationErrors { get; set; } = true;

    /// <summary>Last folder used for "Export to Git".</summary>
    public string LastGitExportDir { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter<ExportSelection>))]
    public ExportSelection GitExportSelection { get; set; } = ExportSelection.SavesAndLabeled;

    public bool GitExportPush { get; set; }

    /// <summary>Mathcad 15's own autosave folder; files that appear there are copied into history.</summary>
    public string MathcadAutosaveDir { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Mathsoft\Mathcad\14\Autosave");

    /// <summary>Mathcad 15 install folder (used for the schema folder and the diff tool).</summary>
    public string MathcadDir { get; set; } = @"C:\Program Files (x86)\Mathcad\Mathcad 15";

    /// <summary>Where versions are stored. Empty means %LOCALAPPDATA%\MathcadVCS\history.</summary>
    public string HistoryDir { get; set; } = "";

    /// <summary>Settings, log and (by default) history. Override with the MATHCADVCS_DATA environment variable.</summary>
    public static string DataDir =>
        Environment.GetEnvironmentVariable("MATHCADVCS_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MathcadVCS");

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");

    public string ResolvedHistoryDir => string.IsNullOrWhiteSpace(HistoryDir) ? Path.Combine(DataDir, "history") : HistoryDir;
    public string SchemaDir => Path.Combine(MathcadDir, "schema");
    public string DiffToolPath => Path.Combine(MathcadDir, "DiffTool", "xmcddiff.exe");
    /// <summary>Mathcad's blank worksheet template; the base for a save-free snapshot of a never-saved sheet.</summary>
    public string BlankTemplatePath => Path.Combine(MathcadDir, "template", "EN", "Normal.xmct");

    public bool IsMathcadAutosaveFile(string path) =>
        !string.IsNullOrEmpty(MathcadAutosaveDir) && Path.IsPathRooted(path) &&
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd('\\'), Path.GetFullPath(MathcadAutosaveDir).TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), Json)?.Clamp() ?? new AppSettings();
        }
        catch (JsonException) { }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Clamp(), Json));
    }

    private AppSettings Clamp()
    {
        PollSeconds = Math.Clamp(PollSeconds, 2, 60);
        AutoSnapshotSeconds = Math.Clamp(AutoSnapshotSeconds, 15, 3600);
        MaxVersionsPerFile = Math.Clamp(MaxVersionsPerFile, 10, 100_000);
        return this;
    }
}
