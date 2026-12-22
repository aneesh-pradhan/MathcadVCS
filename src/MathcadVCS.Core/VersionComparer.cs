using System.Xml;

namespace MathcadVCS.Core;

/// <param name="Diff">The changes, or null if the versions can't be compared.</param>
/// <param name="Problem">Why not, if so.</param>
public sealed record VersionComparison(WorksheetDiffResult? Diff, string? Problem);

/// <summary>Compares stored versions, remembering results since versions never change. Safe to call from any thread.</summary>
public sealed class VersionComparer(HistoryStore store)
{
    private const int MaxCached = 200; // entries hold pictures; keep memory bounded
    private readonly Dictionary<(string Sheet, string Older, string Newer), VersionComparison> _cache = [];

    public VersionComparison Compare(TrackedFile file, VersionEntry older, VersionEntry newer)
    {
        var key = (file.Key, older.Id, newer.Id);
        lock (_cache) if (_cache.TryGetValue(key, out var cached)) return cached;
        var result = Read(file, older, newer);
        lock (_cache)
        {
            if (_cache.Count >= MaxCached) _cache.Clear();
            _cache[key] = result;
        }
        return result;
    }

    private VersionComparison Read(TrackedFile file, VersionEntry older, VersionEntry newer)
    {
        try
        {
            var a = WorksheetValidator.ReadWorksheetXml(store.ReadVersion(file, older), Path.GetExtension(older.FileName));
            var b = WorksheetValidator.ReadWorksheetXml(store.ReadVersion(file, newer), Path.GetExtension(newer.FileName));
            return a is null || b is null ? new(null, "Can't compare: not an XML worksheet.") : new(WorksheetDiff.Compare(a, b), null);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException)
        {
            return new(null, $"Can't compare: one of these versions is not readable. {ex.Message}");
        }
    }

    /// <summary>The version before <paramref name="version"/> in a list that is newest first, or null if it is the oldest.</summary>
    public static VersionEntry? Previous(IEnumerable<VersionEntry> versions, VersionEntry version) =>
        versions.SkipWhile(e => e.Id != version.Id).Skip(1).FirstOrDefault();
}
