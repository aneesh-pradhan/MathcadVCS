namespace MathcadVCS.Core;

/// <summary>
/// The folder where MathcadVCS writes copies of stored versions to open them: a version opened from the history window,
/// both sides of a comparison, a recovered copy after a crash, and a plot picture shown full size. Nothing else removes
/// them, so <see cref="Clean"/> deletes old ones.
/// </summary>
public static class TempCopies
{
    public static string DefaultDir => Path.Combine(Path.GetTempPath(), "MathcadVCS");

    /// <summary>Copies younger than this are kept, so a copy is never removed while it is likely still in use.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    /// <summary>
    /// Deletes copies last written more than <paramref name="maxAge"/> ago, unless one is open in Mathcad or was worked
    /// on. Every sheet open in Mathcad gets a history, so a copy that was only looked at has nothing in its history but
    /// the version taken when it opened; a snapshot or save there means someone edited it (say, a recovered copy they
    /// saved with Ctrl+S instead of Save As), and that copy is kept. Histories of copies that were only looked at are
    /// removed with them, so they stop filling the history window's list.
    /// </summary>
    /// <returns>Number of files deleted.</returns>
    public static int Clean(string dir, HistoryStore store, IEnumerable<string> openPaths, DateTime nowUtc, TimeSpan maxAge)
    {
        if (!Directory.Exists(dir)) return 0;
        var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
        var open = new HashSet<string>(openPaths.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var histories = store.ListTracked()
            .Where(t => !RestoreService.IsUntitled(t.SourcePath) &&
                        string.Equals(Path.GetDirectoryName(Path.GetFullPath(t.SourcePath)), full, StringComparison.OrdinalIgnoreCase))
            .ToLookup(t => Path.GetFullPath(t.SourcePath), StringComparer.OrdinalIgnoreCase);

        bool OnlyLookedAt(string path) =>
            histories[path].All(h => store.ListVersions(h).All(v => v.Kind == VersionKind.Baseline));

        var removed = 0;
        foreach (var path in Directory.EnumerateFiles(full))
        {
            var fi = new FileInfo(path);
            if (nowUtc - fi.LastWriteTimeUtc < maxAge || open.Contains(path) || !OnlyLookedAt(path)) continue;
            try
            {
                if (fi.IsReadOnly) fi.IsReadOnly = false;
                fi.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            removed++;
        }

        // Histories of looked-at copies whose file is gone now (deleted above, or earlier by Windows' own cleanup).
        foreach (var group in histories)
        {
            if (File.Exists(group.Key) || open.Contains(group.Key) || !OnlyLookedAt(group.Key)) continue;
            foreach (var h in group) store.Forget(h);
        }
        return removed;
    }
}
