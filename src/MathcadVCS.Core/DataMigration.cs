namespace MathcadVCS.Core;

public sealed record MigrationResult(string From, string To, int Files, string? Error = null)
{
    public bool Succeeded => Error is null;
}

/// <summary>
/// The one-time move of settings, log and history from %LOCALAPPDATA%\MathcadVCS, where builds up to 1.0 kept them, to a
/// folder outside AppData. Mathcad can't see folders that an MSIX-packaged app creates in AppData.
/// Everything is copied to a temporary folder and compared with the original, then renamed into place in one step, so the
/// new folder is either complete or not there. The old folder is never changed; deleting it is up to the user.
/// </summary>
public static class DataMigration
{
    private const string Staging = "_staging";

    /// <summary>The new folder once it holds anything, else the old one if it does (not moved yet), else the new one.</summary>
    public static string Choose(string oldDir, string newDir) => !HasContent(newDir) && HasContent(oldDir) ? oldDir : newDir;

    /// <summary>Copies the data if that hasn't been done. No other copy of the app may be running.</summary>
    /// <returns>What happened, or null if there was nothing to move.</returns>
    public static MigrationResult? Run(string oldDir, string newDir)
    {
        oldDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(oldDir));
        newDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(newDir));
        var partial = newDir + ".partial";
        try
        {
            if (Choose(oldDir, newDir) != oldDir) return null;

            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true); // an earlier attempt was interrupted
            var files = 0;
            foreach (var source in Directory.EnumerateFiles(oldDir, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(oldDir, source);
                if (IsStaging(relative)) continue;
                var target = Path.Combine(partial, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target);
                if (!SameContent(source, target)) throw new IOException($"The copy of {relative} differs from the original.");
                files++;
            }
            if (files == 0) return null;
            RepointHistory(partial, oldDir, newDir);

            if (Directory.Exists(newDir)) Directory.Delete(newDir); // empty, or Choose would have picked it
            Directory.Move(partial, newDir);
            return new MigrationResult(oldDir, newDir, files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // next time
            return new MigrationResult(oldDir, newDir, 0, ex.Message);
        }
    }

    private static bool HasContent(string dir) => Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any();

    /// <summary>Unfinished snapshots, which are deleted at every start anyway.</summary>
    private static bool IsStaging(string relative) =>
        Path.GetDirectoryName(relative) is { } dir && dir.Equals(Path.Combine("history", Staging), StringComparison.OrdinalIgnoreCase);

    /// <summary>A history folder spelled out in the settings that lies inside the old folder has moved along with it.</summary>
    private static void RepointHistory(string copy, string oldDir, string newDir)
    {
        var path = Path.Combine(copy, "settings.json");
        if (!File.Exists(path)) return;
        var settings = AppSettings.Load(path);
        if (settings.HistoryDir.Length == 0 || !Path.IsPathFullyQualified(settings.HistoryDir)) return;
        var history = Path.GetFullPath(settings.HistoryDir);
        if (!history.StartsWith(oldDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        settings.HistoryDir = newDir + history[oldDir.Length..];
        settings.Save(path);
    }

    private static bool SameContent(string a, string b)
    {
        using var x = File.OpenRead(a);
        using var y = File.OpenRead(b);
        if (x.Length != y.Length) return false;
        var p = new byte[81920];
        var q = new byte[81920];
        while (true)
        {
            var n = x.ReadAtLeast(p, p.Length, throwOnEndOfStream: false);
            var m = y.ReadAtLeast(q, q.Length, throwOnEndOfStream: false);
            if (!p.AsSpan(0, n).SequenceEqual(q.AsSpan(0, m))) return false;
            if (n < p.Length) return true;
        }
    }
}
