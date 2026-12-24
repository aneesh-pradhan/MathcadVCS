using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MathcadVCS.Core;

public enum VersionKind
{
    /// <summary>Taken by MathcadVCS from the open worksheet (Mathcad SaveAs to a private path).</summary>
    AutoSnapshot,
    /// <summary>Snapshot the user asked for from the tray menu.</summary>
    ManualSnapshot,
    /// <summary>The file on disk changed because the user saved in Mathcad.</summary>
    UserSave,
    /// <summary>The file as it was on disk when MathcadVCS first saw it open.</summary>
    Baseline,
    /// <summary>Copy of the on-disk file taken right before a restore overwrote it.</summary>
    PreRestore,
    /// <summary>
    /// Save-free snapshot: equations read live from the open worksheet, merged into the newest good stored version
    /// for text, plots and images. Taken without asking Mathcad to save, so it cannot trigger a crash-on-save and
    /// leaves Mathcad's unsaved-changes prompt alone.
    /// </summary>
    LiveExtract,
    /// <summary>Copy of a file Mathcad wrote to its own autosave folder.</summary>
    MathcadAutosave,
}

public sealed record VersionEntry
{
    public required string Id { get; init; }
    public required DateTimeOffset Time { get; init; }
    public required VersionKind Kind { get; init; }
    public required string FileName { get; init; }
    public required long Size { get; init; }
    /// <summary>Hash of the content with volatile metadata removed; used to skip duplicate versions.</summary>
    public required string ContentHash { get; init; }
    public required ValidationStatus Status { get; init; }
    public List<string> Messages { get; init; } = [];
    /// <summary>Math regions Mathcad reported as errored at snapshot time (only for snapshots).</summary>
    public List<string> RegionErrors { get; init; } = [];
    public string? Note { get; set; }
    /// <summary>The stored file is gzip-compressed (versions/&lt;id&gt;.xmcd.gz). <see cref="Size"/> is the original size.</summary>
    public bool Compressed { get; init; }
    /// <summary>Bytes on disk; equals <see cref="Size"/> for uncompressed versions.</summary>
    public long StoredSize { get; init; }
    /// <summary>The user's own label for this version, e.g. "Submitted HW3".</summary>
    public string? Label { get; init; }
    /// <summary>Pinned versions are never removed by cleanup.</summary>
    public bool Pinned { get; init; }
    /// <summary>
    /// The Mathcad document ID the version carries, "" if it has none that belongs to the sheet; null for versions
    /// stored before this was recorded.
    /// </summary>
    public string? DocumentId { get; init; }

    [JsonIgnore] public bool IsGood => ValidationRules.IsGood(Status);

    /// <summary>Failed its integrity check. Not the same as !<see cref="IsGood"/>: an old .mcd file can't be checked at all.</summary>
    [JsonIgnore] public bool IsDamaged => !IsGood && !IsUncheckable;

    /// <summary>A file type that has no check, such as Mathcad's old binary .mcd. Nothing is known to be wrong with it.</summary>
    [JsonIgnore] public bool IsUncheckable => Status == ValidationStatus.Unsupported && !WorksheetValidator.CanCheck(Path.GetExtension(FileName));
}

public sealed class TrackedFile
{
    public required string Key { get; init; }
    /// <summary>Full path of the original worksheet, or "Untitled:N" for never-saved sheets.</summary>
    public required string SourcePath { get; init; }
    public required string Directory { get; init; }
    /// <summary>Paths this history was kept under before the sheet was renamed or moved, oldest first.</summary>
    public IReadOnlyList<string> PreviousPaths { get; init; } = [];
    /// <summary>The sheet this one started as a copy of (same Mathcad document, the original still exists), if any.</summary>
    public string? CopiedFrom { get; init; }
    public string DisplayName => Path.GetFileName(SourcePath) is { Length: > 0 } n ? n : SourcePath;
}

/// <summary>
/// Plain-file version store. Layout:
/// <code>
/// root/
///   &lt;name&gt;_&lt;pathhash&gt;/
///     source.json          { "sourcePath": ... }
///     index.jsonl          one VersionEntry per line, append-only
///     versions/&lt;id&gt;.xmcd.gz   the stored bytes, gzip-compressed (byte-for-byte identical once decompressed);
///                             older versions and .xmcdz files are stored as plain &lt;id&gt;.xmcd / .xmcdz
/// </code>
/// Files are never modified after writing, so a crash mid-write can at worst lose the newest entry.
/// </summary>
public sealed partial class HistoryStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();
    public string Root { get; }
    public int MaxVersionsPerFile { get; set; }

    public HistoryStore(string root, int maxVersionsPerFile = 2000)
    {
        Root = root;
        MaxVersionsPerFile = maxVersionsPerFile;
        System.IO.Directory.CreateDirectory(root);
    }

    public static string KeyFor(string sourcePath)
    {
        var normalized = sourcePath.Trim().ToLowerInvariant();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..10];
        var name = Path.GetFileNameWithoutExtension(sourcePath);
        if (string.IsNullOrEmpty(name)) name = sourcePath;
        name = UnsafeChars().Replace(name, "_");
        if (name.Length > 40) name = name[..40];
        return $"{name}_{hash}";
    }

    public TrackedFile Track(string sourcePath) => TrackUnder(KeyFor(sourcePath), sourcePath);

    /// <summary>
    /// History for a sheet that was never saved, named like "Untitled:1". Mathcad reuses those names, so each sheet
    /// gets its own history, told apart by when it was first seen. Nothing is written until its first version is stored:
    /// Mathcad opens a blank sheet at every start, and most are never used.
    /// </summary>
    public TrackedFile TrackUntitled(string name, DateTimeOffset firstSeen)
    {
        var key = KeyFor($"{name}|{firstSeen.UtcTicks}");
        return ToTracked(Path.Combine(Root, key), new SourceMeta(name));
    }

    /// <summary>Removes histories of never-saved sheets that hold no versions, which older builds left behind.</summary>
    /// <returns>Number of histories removed.</returns>
    public int RemoveEmptyUntitled()
    {
        lock (_gate)
        {
            var empty = ListTracked().Where(f => RestoreService.IsUntitled(f.SourcePath) && !HasVersions(f.Directory) &&
                !System.IO.Directory.EnumerateFiles(f.Directory, "*", SearchOption.AllDirectories).Any(p => Path.GetFileName(p) is not ("source.json" or "index.jsonl"))).ToList();
            var removed = 0;
            foreach (var f in empty)
            {
                try { System.IO.Directory.Delete(f.Directory, recursive: true); removed++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // next time
            }
            return removed;
        }
    }

    private TrackedFile TrackUnder(string key, string sourcePath, string? copiedFrom = null)
    {
        var dir = Path.Combine(Root, key);
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(Path.Combine(dir, "versions"));
            if (ReadMeta(dir) is { } existing) return ToTracked(dir, existing);
            var meta = new SourceMeta(sourcePath) { CopiedFrom = copiedFrom };
            WriteMeta(dir, meta);
            return ToTracked(dir, meta);
        }
    }

    /// <summary>
    /// History for a sheet that has just been opened, following it if it was renamed or moved.
    /// If no history is kept under <paramref name="sourcePath"/> yet, the file is compared with the other histories:
    /// one whose sheet carries or carried the same Mathcad document ID (see <see cref="IsDocument"/>), whose file no longer exists, and that already holds this
    /// exact content was renamed or moved here; it moves to the new path with everything in it. If the other sheet
    /// still exists, this one is a copy of it (say, one made in Explorer to start the next assignment): it
    /// gets its own history, which records where it came from.
    /// </summary>
    /// <param name="inUse">Paths of sheets open right now; their histories are never moved.</param>
    /// <returns>The history, and the path it was kept under before if it was just moved.</returns>
    public (TrackedFile File, string? MovedFrom) TrackOpened(string sourcePath, IEnumerable<string>? inUse = null)
    {
        var key = KeyFor(sourcePath);
        var dir = Path.Combine(Root, key);
        if (RestoreService.IsUntitled(sourcePath) || (ReadMeta(dir) is not null && HasVersions(dir))) return (Track(sourcePath), null);

        byte[] bytes;
        try { bytes = WorksheetValidator.ReadShared(sourcePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (Track(sourcePath), null); }
        var id = DocumentId(bytes, Path.GetExtension(sourcePath));
        var hash = ContentHash(bytes);
        var busy = new HashSet<string>(inUse ?? [], StringComparer.OrdinalIgnoreCase);

        lock (_gate)
        {
            var candidates = ListTracked()
                .Where(f => !RestoreService.IsUntitled(f.SourcePath) && f.Key != key)
                .Select(f => (File: f, Versions: ListVersions(f)))
                // A history of Mathcad's own autosave copies is not a sheet's history.
                .Where(c => c.Versions.Any(v => v.Kind != VersionKind.MathcadAutosave))
                .ToList();

            var moved = candidates
                .Where(c => !busy.Contains(c.File.SourcePath) && !File.Exists(c.File.SourcePath) && c.Versions.Any(v => v.ContentHash == hash) && IsDocument(c.File, c.Versions, id))
                .OrderByDescending(c => c.Versions[0].Time)
                .Select(c => c.File)
                .FirstOrDefault();
            if (moved is not null && Relink(moved, sourcePath) is { } relinked) return (relinked, moved.SourcePath);

            var original = id is null ? null : candidates
                .Where(c => File.Exists(c.File.SourcePath) && IsDocument(c.File, c.Versions, id))
                // Copies of one sheet share its ID; the one that held this exact content is the likeliest original.
                .OrderByDescending(c => c.Versions.Any(v => v.ContentHash == hash))
                .ThenByDescending(c => c.Versions[0].Time)
                .Select(c => c.File.SourcePath)
                .FirstOrDefault();
            return (TrackUnder(key, sourcePath, original), null);
        }
    }

    /// <summary>
    /// The history a file from Mathcad's autosave folder belongs to: that of the sheet named in its file name, or else of
    /// the only sheet with its document ID, or else of the open never-saved sheet it is numbered after. If none of these
    /// is found it gets a history of its own, under the autosave file's path.
    /// </summary>
    /// <param name="written">When Mathcad wrote the autosave.</param>
    /// <param name="open">The sheets open right now, and when each was first seen open.</param>
    public TrackedFile TrackAutosave(string autosavePath, byte[] bytes, DateTimeOffset written,
        IReadOnlyCollection<(TrackedFile File, DateTimeOffset FirstSeen)> open)
    {
        lock (_gate)
        {
            if (MathcadAutosave.SourcePath(autosavePath) is { } source)
            {
                if (HasVersions(Path.Combine(Root, KeyFor(source)))) return Track(source);
                if (File.Exists(source)) return TrackOpened(source, open.Select(o => o.File.SourcePath)).File;
                // The sheet was renamed or moved after the autosave was written.
                var renamed = ListTracked().Where(f => f.PreviousPaths.Contains(source, StringComparer.OrdinalIgnoreCase)).ToList();
                return renamed.Count == 1 ? renamed[0] : Track(source);
            }

            if (DocumentId(bytes, Path.GetExtension(autosavePath)) is { } id)
            {
                var own = KeyFor(autosavePath);
                var same = ListTracked().Where(f => f.Key != own && IsDocument(f, ListVersions(f), id)).ToList();
                if (same.Count == 1) return same[0];
            }

            // Mathcad reuses the numbers, so a file left over from an earlier session is not the open sheet's.
            if (MathcadAutosave.UntitledName(autosavePath) is { } untitled &&
                open.FirstOrDefault(o => o.File.SourcePath == untitled && written >= o.FirstSeen).File is { } sheet) return sheet;
            return Track(autosavePath);
        }
    }

    /// <summary>
    /// Stores a copy of an autosave file, dated when Mathcad wrote it. Skipped if this copy is already there, or if the
    /// version before it or the newest one holds the same content; autosaves differ from those only in having no pictures.
    /// </summary>
    /// <returns>The stored entry, or null if it was skipped.</returns>
    public VersionEntry? AddAutosave(TrackedFile file, byte[] bytes, ValidationResult validation, DateTimeOffset written, string extension)
    {
        lock (_gate)
        {
            var hash = ContentHash(bytes);
            var versions = ListVersions(file);
            if (versions.Any(v => v.Kind == VersionKind.MathcadAutosave && v.ContentHash == hash)) return null;
            var fingerprint = MathcadAutosave.Fingerprint(bytes, extension);
            foreach (var v in new[] { versions.FirstOrDefault(), versions.FirstOrDefault(v => v.Time <= written) }.OfType<VersionEntry>().Distinct())
            {
                try { if (MathcadAutosave.Fingerprint(ReadVersion(file, v), Path.GetExtension(v.FileName)) == fingerprint) return null; }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { } // can't tell: keep the copy
            }
            return Add(file, bytes, VersionKind.MathcadAutosave, validation, note: "Copied from Mathcad's autosave folder.",
                time: written, force: true, extension: extension);
        }
    }

    /// <summary>Moves a history to a new path: renames its folder and records the old path.</summary>
    private TrackedFile? Relink(TrackedFile file, string newPath)
    {
        var meta = ReadMeta(file.Directory) ?? new SourceMeta(file.SourcePath);
        var newDir = Path.Combine(Root, KeyFor(newPath));
        try
        {
            // An empty history may already be there from an earlier look at this path.
            if (System.IO.Directory.Exists(newDir)) System.IO.Directory.Delete(newDir, recursive: true);
            System.IO.Directory.Move(file.Directory, newDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        var updated = meta with { SourcePath = newPath, PreviousPaths = (meta.PreviousPaths ?? []).Append(file.SourcePath).ToList() };
        WriteMeta(newDir, updated);
        return ToTracked(newDir, updated);
    }

    /// <summary>
    /// Moves every version of <paramref name="from"/> into <paramref name="to"/> and removes the emptied history.
    /// Used when a sheet is saved for the first time: its snapshots from before it had a name join its new history.
    /// </summary>
    /// <returns>Number of versions moved.</returns>
    public int MoveVersions(TrackedFile from, TrackedFile to)
    {
        lock (_gate)
        {
            if (!System.IO.Directory.Exists(from.Directory)) return 0; // nothing was stored before the first save
            var moving = ListVersions(from);
            var target = ListVersions(to).ToList();
            var taken = target.Select(e => e.Id).ToHashSet();
            var moved = 0;
            foreach (var e in moving)
            {
                var entry = e;
                if (taken.Contains(entry.Id)) entry = entry with { Id = entry.Id + "-moved" };
                File.Move(VersionPath(from, e), VersionPath(to, entry), overwrite: true);
                target.Add(entry);
                taken.Add(entry.Id);
                moved++;
            }
            RewriteIndex(to, target);
            try { System.IO.Directory.Delete(from.Directory, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { RewriteIndex(from, []); }
            return moved;
        }
    }

    /// <summary>Deletes a history and every version in it.</summary>
    public void Forget(TrackedFile file)
    {
        lock (_gate)
        {
            try { System.IO.Directory.Delete(file.Directory, recursive: true); }
            catch (DirectoryNotFoundException) { }
        }
    }

    public IReadOnlyList<TrackedFile> ListTracked()
    {
        var result = new List<TrackedFile>();
        foreach (var dir in System.IO.Directory.EnumerateDirectories(Root))
        {
            if (ReadMeta(dir) is { } m) result.Add(ToTracked(dir, m));
        }
        return result.OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static TrackedFile ToTracked(string dir, SourceMeta m) => new()
    {
        Key = Path.GetFileName(dir),
        SourcePath = m.SourcePath,
        Directory = dir,
        PreviousPaths = m.PreviousPaths ?? [],
        CopiedFrom = m.CopiedFrom,
    };

    private static SourceMeta? ReadMeta(string dir)
    {
        var meta = Path.Combine(dir, "source.json");
        if (!File.Exists(meta)) return null;
        try { return JsonSerializer.Deserialize<SourceMeta>(File.ReadAllText(meta), Json); }
        catch (JsonException) { return null; } // damaged metadata
    }

    private static void WriteMeta(string dir, SourceMeta meta)
    {
        var path = Path.Combine(dir, "source.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(meta, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static bool HasVersions(string dir)
    {
        var index = Path.Combine(dir, "index.jsonl");
        return File.Exists(index) && new FileInfo(index).Length > 0;
    }

    /// <summary>
    /// Whether a sheet with document ID <paramref name="id"/> is the one a history keeps, or was copied from it.
    /// A sheet can go through many IDs: a full-copy snapshot gives the open sheet a fresh one, which its next save writes
    /// to the file. So any ID recorded with a version counts, not only that of the last save. A sheet without an ID
    /// matches only a history whose sheet has none.
    /// </summary>
    private bool IsDocument(TrackedFile file, IReadOnlyList<VersionEntry> versions, string? id) =>
        id is null ? DocumentIdOf(file) is null : versions.Any(v => v.DocumentId == id) || DocumentIdOf(file) == id;

    /// <summary>
    /// The Mathcad document ID of the sheet a history keeps, from the newest version read from the file itself.
    /// Remembered in source.json against the version it came from.
    /// </summary>
    private string? DocumentIdOf(TrackedFile file)
    {
        var latest = ListVersions(file).FirstOrDefault(v => v.Kind is VersionKind.UserSave or VersionKind.Baseline or VersionKind.PreRestore);
        if (latest is null) return null;
        var meta = ReadMeta(file.Directory) ?? new SourceMeta(file.SourcePath);
        if (meta.DocumentIdFrom == latest.Id) return meta.DocumentId;
        string? id;
        try { id = DocumentId(ReadVersion(file, latest), Path.GetExtension(latest.FileName)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return null; }
        WriteMeta(file.Directory, meta with { DocumentId = id, DocumentIdFrom = latest.Id });
        return id;
    }

    /// <summary>
    /// The sheet's Mathcad document ID (&lt;identityInfo&gt;&lt;documentID&gt;), upper case, or null if it has none.
    /// Older sheets carry an all-zero ID, which says nothing about which document they are, so that counts as none.
    /// </summary>
    public static string? DocumentId(byte[] bytes, string extension)
    {
        var xml = WorksheetValidator.ReadWorksheetXml(bytes, extension);
        if (xml is null || DocumentIdElement().Match(xml) is not { Success: true } m) return null;
        var id = m.Groups[1].Value.Trim().ToUpperInvariant();
        return id.Length == 0 || id.All(c => c is '0' or '-') ? null : id;
    }

    public IReadOnlyList<VersionEntry> ListVersions(TrackedFile file)
    {
        var index = Path.Combine(file.Directory, "index.jsonl");
        if (!File.Exists(index)) return [];
        var list = new List<VersionEntry>();
        string[] lines;
        lock (_gate) lines = File.ReadAllLines(index);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var e = JsonSerializer.Deserialize<VersionEntry>(line, Json);
                if (e is not null && File.Exists(VersionPath(file, e))) list.Add(e);
            }
            catch (JsonException) { /* a torn last line after a crash; ignore */ }
        }
        return list.OrderByDescending(e => e.Time).ToList();
    }

    public VersionEntry? Latest(TrackedFile file) => ListVersions(file).FirstOrDefault();

    /// <summary>The newest version that isn't damaged, as far as that can be told.</summary>
    public VersionEntry? LatestGood(TrackedFile file) => ListVersions(file).FirstOrDefault(e => !e.IsDamaged);

    /// <summary>Path of the stored file. Read it with <see cref="ReadVersion"/>: it may be compressed.</summary>
    public string VersionPath(TrackedFile file, VersionEntry e) =>
        Path.Combine(file.Directory, "versions", e.Id + Path.GetExtension(e.FileName) + (e.Compressed ? ".gz" : ""));

    /// <summary>The version's original bytes, decompressed if needed.</summary>
    public byte[] ReadVersion(TrackedFile file, VersionEntry e)
    {
        var stored = File.ReadAllBytes(VersionPath(file, e));
        return e.Compressed ? Decompress(stored) : stored;
    }

    /// <summary>
    /// Worksheet XML is very repetitive (styles, settings, base64 pictures), so versions are stored gzip-compressed,
    /// typically at a fifth of their size or less. .xmcdz files are already zip archives and are stored as they are.
    /// </summary>
    private static (byte[] Data, bool Compressed) Pack(byte[] bytes, string extension)
    {
        if (extension.Equals(".xmcdz", StringComparison.OrdinalIgnoreCase) || bytes.Length < 256) return (bytes, false);
        var packed = Compress(bytes);
        return packed.Length < bytes.Length ? (packed, true) : (bytes, false);
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) gz.Write(bytes);
        return ms.ToArray();
    }

    private static byte[] Decompress(byte[] bytes)
    {
        using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Stores a version unless its content matches the newest stored version. When <paramref name="regionErrors"/>
    /// is given, a version with the same content but a different set of errors is still stored, because Mathcad
    /// flags errors only after it evaluates a region, which can be after the previous snapshot. A user save with the same
    /// content as an automatic copy is stored too: cleanup may remove that copy, and exports leave it out.
    /// Returns the stored entry, or null if it was a duplicate.
    /// </summary>
    /// <param name="extension">File extension of <paramref name="bytes"/>; defaults to the source file's.</param>
    public VersionEntry? Add(TrackedFile file, byte[] bytes, VersionKind kind, ValidationResult validation,
        IEnumerable<string>? regionErrors = null, string? note = null, DateTimeOffset? time = null, bool force = false,
        string? extension = null)
    {
        var contentHash = ContentHash(bytes);
        var errors = regionErrors?.ToList();
        lock (_gate)
        {
            if (!force && Latest(file) is { } last && last.ContentHash == contentHash &&
                !(kind == VersionKind.UserSave && IsAutomatic(last.Kind)) &&
                (errors is null || errors.SequenceEqual(last.RegionErrors))) return null;

            var now = time ?? DateTimeOffset.Now;
            var ext = extension ?? Path.GetExtension(file.SourcePath);
            if (string.IsNullOrEmpty(ext) || ext.Contains(':')) ext = ".xmcd";
            var (stored, compressed) = Pack(bytes, ext);
            var entry = new VersionEntry
            {
                Id = $"{now:yyyyMMdd-HHmmss-fff}-{kind}",
                Time = now,
                Kind = kind,
                FileName = Path.GetFileNameWithoutExtension(file.DisplayName) + ext,
                Size = bytes.LongLength,
                ContentHash = contentHash,
                Status = validation.Status,
                Messages = validation.Messages.ToList(),
                RegionErrors = errors ?? [],
                Note = note,
                Compressed = compressed,
                StoredSize = stored.LongLength,
                // A save-free snapshot has the ID of what it was built on, which may be Mathcad's blank template.
                DocumentId = kind == VersionKind.LiveExtract ? "" : DocumentId(bytes, ext) ?? "",
            };
            if (RestoreService.IsUntitled(file.SourcePath)) TrackUnder(file.Key, file.SourcePath); // see TrackUntitled
            var path = VersionPath(file, entry);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, stored);
            File.Move(tmp, path, overwrite: true);
            File.AppendAllText(Path.Combine(file.Directory, "index.jsonl"), JsonSerializer.Serialize(entry, Json) + Environment.NewLine);
            Prune(file);
            return entry;
        }
    }

    /// <summary>
    /// Stores the file of a sheet that was just found open. If the sheet already has unsaved changes, its file is older
    /// than what is on screen, and maybe than versions already here (MathcadVCS was restarted, say). It is then dated when
    /// it was written, and skipped if its content is held, so that it doesn't pass for the newest version after a crash.
    /// </summary>
    /// <returns>The stored entry, or null if it was a duplicate.</returns>
    public VersionEntry? AddBaseline(TrackedFile file, byte[] bytes, ValidationResult validation, DateTimeOffset written, bool unsavedChanges)
    {
        if (!unsavedChanges) return Add(file, bytes, VersionKind.Baseline, validation);
        lock (_gate)
        {
            var hash = ContentHash(bytes);
            if (ListVersions(file).Any(v => v.ContentHash == hash)) return null;
            return Add(file, bytes, VersionKind.Baseline, validation, time: written);
        }
    }

    /// <summary>
    /// Drops the oldest automatic versions (snapshots, save-free snapshots, Mathcad autosave copies) beyond the limit.
    /// User saves, manual snapshots, baselines, pre-restore copies and pinned versions are kept, as is the newest good
    /// version.
    /// </summary>
    private int Prune(TrackedFile file)
    {
        var all = ListVersions(file);
        var removable = Prunable(all, MaxVersionsPerFile);
        if (removable.Count == 0) return 0;
        foreach (var e in all.Where(e => removable.Contains(e.Id)))
        {
            try { File.Delete(VersionPath(file, e)); } catch (IOException) { }
        }
        RewriteIndex(file, all.Where(e => !removable.Contains(e.Id)));
        return removable.Count;
    }

    private static bool IsAutomatic(VersionKind kind) =>
        kind is VersionKind.AutoSnapshot or VersionKind.LiveExtract or VersionKind.MathcadAutosave;

    private static HashSet<string> Prunable(IReadOnlyList<VersionEntry> all, int max)
    {
        if (max <= 0 || all.Count <= max) return [];
        var latestGood = all.FirstOrDefault(e => e.IsGood)?.Id;
        return all
            .Where(e => IsAutomatic(e.Kind) && !e.Pinned && e.Id != latestGood)
            .OrderBy(e => e.Time)
            .Take(all.Count - max)
            .Select(e => e.Id)
            .ToHashSet();
    }

    /// <summary>How many versions, across all worksheets, cleanup would remove under a limit of <paramref name="max"/>.</summary>
    public int CountPrunable(int max)
    {
        lock (_gate) return ListTracked().Sum(f => Prunable(ListVersions(f), max).Count);
    }

    /// <summary>Applies the current limit to every worksheet now, instead of at each one's next new version.</summary>
    public int PruneAll()
    {
        lock (_gate) return ListTracked().Sum(Prune);
    }

    /// <summary>
    /// Sets the user's label and pin on a stored version. An empty label removes it.
    /// Returns the updated entry, or null if the version no longer exists.
    /// </summary>
    public VersionEntry? Annotate(TrackedFile file, string versionId, string? label, bool pinned)
    {
        lock (_gate)
        {
            var all = ListVersions(file).ToList();
            var i = all.FindIndex(e => e.Id == versionId);
            if (i < 0) return null;
            all[i] = all[i] with { Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(), Pinned = pinned };
            RewriteIndex(file, all);
            return all[i];
        }
    }

    /// <summary>Replaces the index atomically (write a temp file, then rename over the old one).</summary>
    private void RewriteIndex(TrackedFile file, IEnumerable<VersionEntry> entries)
    {
        var index = Path.Combine(file.Directory, "index.jsonl");
        File.WriteAllLines(index + ".tmp", entries.OrderBy(e => e.Time).Select(e => JsonSerializer.Serialize(e, Json)));
        File.Move(index + ".tmp", index, overwrite: true);
    }

    /// <summary>
    /// Compresses versions stored before compression existed. Each file is compressed, checked by decompressing it, and
    /// recorded in the index before the uncompressed original is deleted, so an interruption at any point loses
    /// nothing (at worst an orphaned .gz is left and redone next time).
    /// </summary>
    /// <returns>Number of versions compressed and bytes saved.</returns>
    public (int Versions, long BytesSaved) CompressExisting(CancellationToken cancel = default)
    {
        var count = 0;
        long saved = 0;
        foreach (var file in ListTracked())
        {
            if (cancel.IsCancellationRequested) break;
            lock (_gate)
            {
                var all = ListVersions(file).OrderBy(e => e.Time).ToList();
                if (!all.Any(e => !e.Compressed)) continue;
                var updated = new List<VersionEntry>(all.Count);
                var originals = new List<string>();
                foreach (var e in all)
                {
                    if (e.Compressed || cancel.IsCancellationRequested) { updated.Add(e); continue; }
                    var plainPath = VersionPath(file, e);
                    var bytes = File.ReadAllBytes(plainPath);
                    var (data, compressed) = Pack(bytes, Path.GetExtension(e.FileName));
                    if (!compressed || !Decompress(data).AsSpan().SequenceEqual(bytes)) { updated.Add(e); continue; }
                    var packed = e with { Compressed = true, StoredSize = data.LongLength };
                    var gzPath = VersionPath(file, packed);
                    File.WriteAllBytes(gzPath + ".tmp", data);
                    File.Move(gzPath + ".tmp", gzPath, overwrite: true);
                    updated.Add(packed);
                    originals.Add(plainPath);
                    count++;
                    saved += bytes.LongLength - data.LongLength;
                }
                if (originals.Count == 0) continue;
                RewriteIndex(file, updated);
                foreach (var p in originals)
                {
                    try { File.Delete(p); } catch (IOException) { }
                }
            }
        }
        return (count, saved);
    }

    /// <summary>
    /// Hash that ignores what Mathcad rewrites on every save (the digest PI and the revision/version GUIDs),
    /// so two saves of an unchanged sheet count as the same content.
    /// </summary>
    public static string ContentHash(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Contains("<worksheet", StringComparison.Ordinal))
        {
            text = DigestLine().Replace(text, string.Empty);
            text = IdentityInfo().Replace(text, string.Empty);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed record SourceMeta(string SourcePath)
    {
        public List<string>? PreviousPaths { get; init; }
        public string? CopiedFrom { get; init; }
        public string? DocumentId { get; init; }
        /// <summary>Id of the version <see cref="DocumentId"/> was read from.</summary>
        public string? DocumentIdFrom { get; init; }
    }

    [GeneratedRegex(@"<identityInfo>.*?<documentID>([^<]*)</documentID>", RegexOptions.Singleline)]
    private static partial Regex DocumentIdElement();

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex UnsafeChars();

    [GeneratedRegex(@"<\?validation-md5-digest[^?]*\?>\r?\n?")]
    private static partial Regex DigestLine();

    [GeneratedRegex(@"<identityInfo>.*?</identityInfo>", RegexOptions.Singleline)]
    private static partial Regex IdentityInfo();
}
