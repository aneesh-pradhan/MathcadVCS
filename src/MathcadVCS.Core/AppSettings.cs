using System.Text.Json;
using System.Text.Json.Serialization;

namespace MathcadVCS.Core;

/// <summary>How an automatic or manual snapshot is taken.</summary>
public enum SnapshotMethod
{
    /// <summary>Save a full copy, but take a save-free snapshot while the sheet has equation errors (or if saving fails).</summary>
    Auto,
    /// <summary>Always save a full copy through Mathcad (captures everything).</summary>
    SaveCopy,
    /// <summary>Never ask Mathcad to save: equations are read live, text/plots/images come from the newest stored version.</summary>
    SaveFree,
}

public sealed class AppSettings
{
    public const int MinPollSeconds = 2, MaxPollSeconds = 60;
    public const int MinAutoSnapshotSeconds = 15, MaxAutoSnapshotSeconds = 3600;
    public const int MinVersionsPerFile = 10, MaxVersionsPerFileLimit = 100_000;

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

    /// <summary>Where versions are stored. Empty means %USERPROFILE%\XmcdHistory\history.</summary>
    public string HistoryDir { get; set; } = "";

    /// <summary>Settings, log and (by default) history. Override with the MATHCADVCS_DATA environment variable.</summary>
    public static string DataDir => CustomDataDir ?? DataMigration.Choose(OldDataDir, NewDataDir);

    private static string? CustomDataDir => Environment.GetEnvironmentVariable("MATHCADVCS_DATA") is { Length: > 0 } dir ? dir : null;

    /// <summary>Outside AppData, so that Mathcad can also see it when the app runs from an MSIX package.</summary>
    private static string NewDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "XmcdHistory");
    private static string OldDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MathcadVCS");

    /// <summary>Moves the data of an older build to today's folder; see <see cref="DataMigration"/>. Call before using any of it.</summary>
    /// <returns>What happened, or null if there was nothing to move.</returns>
    public static MigrationResult? MigrateData() => CustomDataDir is null ? DataMigration.Run(OldDataDir, NewDataDir) : null;

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");

    public string ResolvedHistoryDir => string.IsNullOrWhiteSpace(HistoryDir) ? Path.Combine(DataDir, "history") : HistoryDir;
    public string MathcadExePath => Path.Combine(MathcadDir, "mathcad.exe");
    public string SchemaDir => Path.Combine(MathcadDir, "schema");
    public string DiffToolPath => Path.Combine(MathcadDir, "DiffTool", "xmcddiff.exe");
    /// <summary>Mathcad's blank worksheet template; the base for a save-free snapshot of a never-saved sheet.</summary>
    public string BlankTemplatePath => Path.Combine(MathcadDir, "template", "EN", "Normal.xmct");

    public bool IsMathcadAutosaveFile(string path) =>
        !string.IsNullOrEmpty(MathcadAutosaveDir) && Path.IsPathRooted(path) &&
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd('\\'), Path.GetFullPath(MathcadAutosaveDir).TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load() => Load(SettingsPath);

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json)?.Normalize() ?? new AppSettings();
        }
        catch (JsonException) { }
        return new AppSettings();
    }

    public void Save() => Save(SettingsPath);

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Normalize(), Json));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Brings numbers into their allowed ranges and tidies folder paths.</summary>
    public AppSettings Normalize()
    {
        PollSeconds = Math.Clamp(PollSeconds, MinPollSeconds, MaxPollSeconds);
        AutoSnapshotSeconds = Math.Clamp(AutoSnapshotSeconds, MinAutoSnapshotSeconds, MaxAutoSnapshotSeconds);
        MaxVersionsPerFile = Math.Clamp(MaxVersionsPerFile, MinVersionsPerFile, MaxVersionsPerFileLimit);
        HistoryDir = (HistoryDir ?? "").Trim();
        MathcadDir = (MathcadDir ?? "").Trim();
        MathcadAutosaveDir = (MathcadAutosaveDir ?? "").Trim();
        LastGitExportDir ??= "";
        return this;
    }

    /// <summary>An independent copy, for editing in a dialog before the changes are applied.</summary>
    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json)!;

    /// <summary>
    /// Copies every setting from <paramref name="other"/> into this instance. The running services hold this instance,
    /// so most changes take effect at their next use.
    /// </summary>
    public void CopyFrom(AppSettings other)
    {
        foreach (var p in typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            if (p is { CanRead: true, CanWrite: true }) p.SetValue(this, p.GetValue(other));
    }

    /// <summary>The defaults for everything a settings window shows; the last choices made for a Git export stay.</summary>
    public AppSettings Defaults() =>
        new() { LastGitExportDir = LastGitExportDir, GitExportSelection = GitExportSelection, GitExportPush = GitExportPush };

    /// <summary>Problems that make the settings unusable; empty when they can be saved.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (HistoryDir.Length > 0 && !IsRootedFolder(HistoryDir))
            problems.Add("The history folder must be a full path, such as D:\\Mathcad history.");
        if (MathcadAutosaveDir.Length > 0 && !IsRootedFolder(MathcadAutosaveDir))
            problems.Add("Mathcad's autosave folder must be a full path.");
        if (MathcadDir.Length == 0 || !IsRootedFolder(MathcadDir))
            problems.Add("The Mathcad folder must be a full path.");
        return problems;
    }

    /// <summary>Things worth a second look that don't stop the settings from being saved.</summary>
    public IReadOnlyList<string> Warnings()
    {
        var warnings = new List<string>();
        if (IsRootedFolder(MathcadDir) && !File.Exists(MathcadExePath))
            warnings.Add($"mathcad.exe was not found in {MathcadDir}. Schema checks and Worksheet Compare need the right folder.");
        if (MathcadAutosaveDir.Length > 0 && IsRootedFolder(MathcadAutosaveDir) && !Directory.Exists(MathcadAutosaveDir))
            warnings.Add($"Mathcad's autosave folder {MathcadAutosaveDir} does not exist (yet); nothing will be copied until it does.");
        return warnings;
    }

    /// <summary>Names of the changed settings that take effect only after MathcadVCS restarts.</summary>
    public static IReadOnlyList<string> ChangesNeedingRestart(AppSettings before, AppSettings after)
    {
        var changes = new List<string>();
        if (!SamePath(before.ResolvedHistoryDir, after.ResolvedHistoryDir)) changes.Add("history folder");
        if (!SamePath(before.SchemaDir, after.SchemaDir)) changes.Add("Mathcad folder (schema checks)");
        return changes;
    }

    private static bool IsRootedFolder(string path)
    {
        try { return Path.IsPathFullyQualified(path) && Path.GetFullPath(path).Length > 0; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static bool SamePath(string a, string b)
    {
        static string Norm(string p)
        {
            try { return Path.GetFullPath(p).TrimEnd('\\'); } catch (Exception) { return p.Trim(); }
        }
        return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
    }
}
