using MathcadVCS.Core;
using Microsoft.UI.Xaml.Media;

namespace XmcdHistory;

// What the lists show. ToString is what screen readers say.

/// <summary>A worksheet in the list on the left.</summary>
public sealed class SheetRow(TrackedFile file, IReadOnlyList<VersionEntry> versions)
{
    private readonly int _pinned = versions.Count(v => v.Pinned);
    public TrackedFile File { get; } = file;
    public string Name { get; } = VersionText.Sheet(file, versions);
    public string Count => $"{versions.Count} version{(versions.Count == 1 ? "" : "s")}{(_pinned > 0 ? $" · {_pinned} pinned" : "")}";
    public string Path => File.SourcePath;
    public override string ToString() => $"{Name}, {Count}";
}

/// <summary>A version in the list in the middle.</summary>
public sealed class VersionRow(VersionEntry version)
{
    public VersionEntry Version { get; } = version;
    public string Title => Version.Label ?? VersionText.Kind(Version.Kind);
    public string Detail => $"{Version.Time.LocalDateTime:T}{(Version.Label is null ? "" : $" · {VersionText.Kind(Version.Kind)}")} · {Version.Size / 1024.0:0.0} KB";
    public bool Pinned => Version.Pinned;
    public bool Damaged => Version.IsDamaged;
    public bool HasErrors => !Version.IsDamaged && Version.RegionErrors.Count > 0;
    public string Glyph => Version.Kind switch
    {
        VersionKind.UserSave => "\uE74E",       // Save
        VersionKind.ManualSnapshot => "\uE722", // Camera
        VersionKind.Baseline => "\uE8E5",       // OpenFile
        VersionKind.PreRestore => "\uE7A7",     // Undo
        VersionKind.LiveExtract => "\uE945",    // LightningBolt
        VersionKind.MathcadAutosave => "\uE895", // Sync
        _ => "\uE823",                          // Recent
    };
    public override string ToString() =>
        $"{Title}, {Detail}{(Pinned ? ", pinned" : "")}{(Damaged ? ", damaged" : "")}{(HasErrors ? ", has equation errors" : "")}";
}

/// <summary>One day's versions.</summary>
public sealed class VersionGroup(string day, IEnumerable<VersionRow> rows) : List<VersionRow>(rows)
{
    public string Day { get; } = day;
    public override string ToString() => Day;
}

/// <summary>An entry of the change list.</summary>
public sealed class ChangeLine(ChangeRow row)
{
    public bool Added => row.Kind == ChangeKind.Added;
    public bool Removed => row.Kind == ChangeKind.Removed;
    public bool Edited => row.Kind == ChangeKind.Changed;
    public bool Moved => row.Kind == ChangeKind.Moved;
    public string Caption => row.Kind switch
    {
        ChangeKind.Moved => "Moved",
        ChangeKind.Added => $"{Region} added",
        ChangeKind.Removed => $"{Region} removed",
        _ => $"{Region} changed",
    };
    private string Region => row.Region.Length == 0 ? "Region" : char.ToUpperInvariant(row.Region[0]) + row.Region[1..];
    public string Text => row.Text;
    public string NewText => row.NewText ?? "";
    public bool HasNewText => row.NewText is not null;
    public string Detail => row.Detail ?? "";
    public bool HasDetail => row.Detail is not null;
    public string Error => row.Error ?? "";
    public bool HasError => row.Error is not null;
    public override string ToString() =>
        $"{Caption}: {Text}{(HasNewText ? $", now {NewText}" : "")}{(HasDetail ? $", {Detail}" : "")}{(HasError ? $", error: {Error}" : "")}";
}

/// <summary>A changed plot or picture, before and after.</summary>
public sealed class PictureCard
{
    public required string Title { get; init; }
    public required string What { get; init; }
    public ImageSource? Before { get; init; }
    public ImageSource? After { get; init; }
    /// <summary>The stored PNG or JPEG files, for opening full size.</summary>
    public byte[]? BeforeFile { get; init; }
    public byte[]? AfterFile { get; init; }
    public string BeforeMissing { get; init; } = "";
    public string AfterMissing { get; init; } = "";
    public string AfterCaption { get; init; } = "After";
    public string Note { get; init; } = "";
    public bool HasBefore => Before is not null;
    public bool HasAfter => After is not null;
    public bool NoBefore => Before is null;
    public bool NoAfter => After is null;
    public bool HasNote => Note.Length > 0;
    public override string ToString() => $"{Title}, {What}";
}
