namespace MathcadVCS.Core;

/// <summary>How versions are described to the user.</summary>
public static class VersionText
{
    public static string Kind(VersionKind k) => k switch
    {
        VersionKind.AutoSnapshot => "Auto snapshot",
        VersionKind.ManualSnapshot => "Manual snapshot",
        VersionKind.UserSave => "Your save",
        VersionKind.Baseline => "When opened",
        VersionKind.PreRestore => "Before restore",
        VersionKind.LiveExtract => "Save-free snapshot",
        VersionKind.MathcadAutosave => "Mathcad autosave",
        _ => k.ToString(),
    };

    public static string Status(ValidationStatus s) => s switch
    {
        ValidationStatus.Valid => "OK",
        ValidationStatus.NoDigest => "OK (no digest)",
        ValidationStatus.DigestMismatch => "OK (digest differs)",
        ValidationStatus.SchemaInvalid => "⚠ Schema errors",
        ValidationStatus.Malformed => "⚠ Corrupt",
        ValidationStatus.Unsupported => "Not checked",
        _ => s.ToString(),
    };

    public static string Size(VersionEntry v) =>
        v.Compressed ? $"{v.Size / 1024.0:0.0} KB ({v.StoredSize / 1024.0:0.0} KB stored)" : $"{v.Size / 1024.0:0.0} KB";

    /// <summary>The version's label, or else its kind, and when it was made.</summary>
    public static string Name(VersionEntry v) => $"{v.Label ?? Kind(v.Kind)}, {v.Time.LocalDateTime:g}";

    /// <summary>What a version offered after a crash is, and how old: "save-free snapshot, 3 min ago".</summary>
    public static string Recovery(VersionEntry v, DateTimeOffset now)
    {
        var kind = v.Kind switch
        {
            VersionKind.LiveExtract => "save-free snapshot",
            VersionKind.UserSave => "your last save",
            VersionKind.Baseline => "the file as opened",
            VersionKind.MathcadAutosave => "Mathcad autosave",
            _ => "snapshot",
        };
        var age = now - v.Time;
        var ago = age.TotalMinutes < 1 ? "under a minute ago" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : $"at {v.Time.LocalDateTime:g}";
        return $"{kind}, {ago}";
    }

    /// <summary>
    /// The name to list a worksheet under. Mathcad reuses "Untitled:1" and so on; each unsaved sheet has its own history,
    /// told apart by date.
    /// </summary>
    /// <param name="versions">The sheet's versions, newest first.</param>
    public static string Sheet(TrackedFile file, IReadOnlyList<VersionEntry> versions) =>
        RestoreService.IsUntitled(file.SourcePath) && !SampleHistory.IsSample(file) && versions.Count > 0
            ? $"{file.DisplayName} of {versions[^1].Time.LocalDateTime:g}" : file.DisplayName;

    /// <summary>A number of seconds as "45 s", "2 min" or "1 min 30 s".</summary>
    public static string Duration(int seconds) =>
        seconds < 60 ? $"{seconds} s" : seconds % 60 == 0 ? $"{seconds / 60} min" : $"{seconds / 60} min {seconds % 60} s";

    /// <summary>The heading for a day's versions: "Today", "Yesterday" or the date.</summary>
    public static string Day(DateTime day, DateTime today) =>
        day.Date == today.Date ? "Today" : day.Date == today.Date.AddDays(-1) ? "Yesterday"
        : day.Year == today.Year ? $"{day:dddd, MMMM d}" : $"{day:MMMM d, yyyy}";
}
