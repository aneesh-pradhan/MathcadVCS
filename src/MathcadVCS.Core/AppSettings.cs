using System.Text.Json;

namespace MathcadVCS.Core;

public sealed class AppSettings
{
    /// <summary>How often to check Mathcad for open worksheets and saved files.</summary>
    public int PollSeconds { get; set; } = 5;

    /// <summary>Minimum time between automatic snapshots of a worksheet that has unsaved changes.</summary>
    public int AutoSnapshotSeconds { get; set; } = 120;

    /// <summary>Automatic snapshots kept per worksheet (user saves are always kept).</summary>
    public int MaxVersionsPerFile { get; set; } = 500;

    public bool AutoSnapshotPaused { get; set; }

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
