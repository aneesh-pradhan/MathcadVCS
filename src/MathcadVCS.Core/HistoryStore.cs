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

    [JsonIgnore] public bool IsGood => ValidationRules.IsGood(Status);
}

public sealed class TrackedFile
{
    public required string Key { get; init; }
    /// <summary>Full path of the original worksheet, or "Untitled:N" for never-saved sheets.</summary>
    public required string SourcePath { get; init; }
    public required string Directory { get; init; }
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

    public TrackedFile Track(string sourcePath)
    {
        var key = KeyFor(sourcePath);
        var dir = Path.Combine(Root, key);
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(Path.Combine(dir, "versions"));
            var meta = Path.Combine(dir, "source.json");
            if (!File.Exists(meta))
                File.WriteAllText(meta, JsonSerializer.Serialize(new SourceMeta(sourcePath), Json));
        }
        return new TrackedFile { Key = key, SourcePath = sourcePath, Directory = dir };
    }

    public IReadOnlyList<TrackedFile> ListTracked()
    {
        var result = new List<TrackedFile>();
        foreach (var dir in System.IO.Directory.EnumerateDirectories(Root))
        {
            var meta = Path.Combine(dir, "source.json");
            if (!File.Exists(meta)) continue;
            try
            {
                var m = JsonSerializer.Deserialize<SourceMeta>(File.ReadAllText(meta), Json);
                if (m is not null) result.Add(new TrackedFile { Key = Path.GetFileName(dir), SourcePath = m.SourcePath, Directory = dir });
            }
            catch (JsonException) { /* skip damaged metadata */ }
        }
        return result.OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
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

    public VersionEntry? LatestGood(TrackedFile file) => ListVersions(file).FirstOrDefault(e => e.IsGood);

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
    /// flags errors only after it evaluates a region, which can be after the previous snapshot.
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
            };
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

    private static HashSet<string> Prunable(IReadOnlyList<VersionEntry> all, int max)
    {
        if (max <= 0 || all.Count <= max) return [];
        var latestGood = all.FirstOrDefault(e => e.IsGood)?.Id;
        return all
            .Where(e => e.Kind is VersionKind.AutoSnapshot or VersionKind.LiveExtract or VersionKind.MathcadAutosave && !e.Pinned && e.Id != latestGood)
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

    private sealed record SourceMeta(string SourcePath);

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex UnsafeChars();

    [GeneratedRegex(@"<\?validation-md5-digest[^?]*\?>\r?\n?")]
    private static partial Regex DigestLine();

    [GeneratedRegex(@"<identityInfo>.*?</identityInfo>", RegexOptions.Singleline)]
    private static partial Regex IdentityInfo();
}
