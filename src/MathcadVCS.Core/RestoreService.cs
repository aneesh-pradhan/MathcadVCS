using System.Text;

namespace MathcadVCS.Core;

/// <param name="tempDir">Where <see cref="MakeTempCopy"/> writes; defaults to <see cref="TempCopies.DefaultDir"/>.</param>
public sealed class RestoreService(HistoryStore store, WorksheetValidator validator, string? tempDir = null)
{
    public string TempDir { get; } = tempDir ?? TempCopies.DefaultDir;

    /// <summary>
    /// Writes a stored version back to the worksheet's original path. The file currently on disk is first
    /// stored as a <see cref="VersionKind.PreRestore"/> version, so a restore can always be undone.
    /// The caller must make sure the worksheet is not open in Mathcad (Mathcad would overwrite it on its next save).
    /// </summary>
    /// <exception cref="IOException">The file can't be replaced, for example because Mathcad has it open. Nothing was changed.</exception>
    public void RestoreToOriginal(TrackedFile file, VersionEntry version)
    {
        if (IsUntitled(file.SourcePath))
            throw new InvalidOperationException("This sheet was never saved, so it has no original file. Use \"Save copy as…\" instead.");
        var (stored, wanted) = (Path.GetExtension(version.FileName), Path.GetExtension(file.SourcePath));
        if (!SameFormat(stored, wanted))
            throw new InvalidOperationException($"This version is stored as {stored}, but {file.DisplayName} is a {wanted} file. Use \"Save copy as…\" instead. Nothing was changed.");
        var bytes = store.ReadVersion(file, version);
        if (File.Exists(file.SourcePath))
        {
            CheckReplaceable(file.SourcePath); // before anything is added to the history
            var current = WorksheetValidator.ReadShared(file.SourcePath);
            store.Add(file, current, VersionKind.PreRestore, validator.ValidateBytes(current, Path.GetExtension(file.SourcePath)),
                note: $"On-disk file before restoring {version.Id}", force: true);
        }
        AtomicWrite(file.SourcePath, bytes);
    }

    /// <summary>Copies a stored version to any path (e.g. to open it side by side).</summary>
    public string SaveCopy(TrackedFile file, VersionEntry version, string destinationPath)
    {
        AtomicWrite(destinationPath, store.ReadVersion(file, version));
        return destinationPath;
    }

    /// <summary>A readable temp-folder copy named after the worksheet and version time.</summary>
    public string MakeTempCopy(TrackedFile file, VersionEntry version)
    {
        return SaveCopy(file, version, TempPath(version, Path.GetExtension(version.FileName)));
    }

    /// <summary>A temp-folder web page that shows a stored version without Mathcad (see <see cref="WebReader"/>).</summary>
    /// <param name="name">Shown as the sheet's name.</param>
    public string MakeTempPage(TrackedFile file, VersionEntry version, string name)
    {
        var path = TempPath(version, ".html");
        AtomicWrite(path, Encoding.UTF8.GetBytes(WebReader.Page(ForReader(file, version, name))));
        return path;
    }

    /// <summary>A temp-folder web page that shows two stored versions side by side.</summary>
    /// <param name="name">What to call each version.</param>
    public string MakeTempComparison(TrackedFile file, VersionEntry older, VersionEntry newer, Func<VersionEntry, string> name)
    {
        var page = WebReader.ComparePage(ForReader(file, older, name(older)), ForReader(file, newer, name(newer)));
        var path = Path.Combine(TempDir, $"{Path.GetFileNameWithoutExtension(newer.FileName)} ({older.Time:yyyy-MM-dd HH.mm.ss} to {newer.Time:yyyy-MM-dd HH.mm.ss}).html");
        AtomicWrite(path, Encoding.UTF8.GetBytes(page));
        return path;
    }

    /// <summary>A temp-folder web page that shows any worksheet file.</summary>
    public string MakeTempPage(string worksheet)
    {
        var path = Path.Combine(TempDir, $"{Stem(worksheet)}.html");
        AtomicWrite(path, Encoding.UTF8.GetBytes(WebReader.Page(ForReader(worksheet, Path.GetFileName(worksheet)))));
        return path;
    }

    /// <summary>A temp-folder web page that shows two worksheet files side by side.</summary>
    public string MakeTempComparison(string older, string newer)
    {
        var sameName = Path.GetFileName(older).Equals(Path.GetFileName(newer), StringComparison.OrdinalIgnoreCase);
        string Name(string path) => sameName ? path : Path.GetFileName(path);
        var page = WebReader.ComparePage(ForReader(older, Name(older)), ForReader(newer, Name(newer)));
        var path = Path.Combine(TempDir, $"{Stem(older)} and {Stem(newer)}.html");
        AtomicWrite(path, Encoding.UTF8.GetBytes(page));
        return path;
    }

    private static ReaderSheet ForReader(string worksheet, string name) =>
        new(WorksheetValidator.ReadShared(worksheet), Path.GetExtension(worksheet), name);

    private static string Stem(string path) => Path.GetFileNameWithoutExtension(path) is { Length: > 80 } name ? name[..80] : Path.GetFileNameWithoutExtension(path);

    private ReaderSheet ForReader(TrackedFile file, VersionEntry version, string name) =>
        new(store.ReadVersion(file, version), Path.GetExtension(version.FileName), name);

    private string TempPath(VersionEntry version, string extension) =>
        Path.Combine(TempDir, $"{Path.GetFileNameWithoutExtension(version.FileName)} ({version.Time:yyyy-MM-dd HH.mm.ss} {version.Kind}){extension}");

    public static bool IsUntitled(string sourcePath) => !Path.IsPathRooted(sourcePath);

    /// <summary>
    /// Snapshots of .mcd sheets and save-free snapshots of .xmcdz sheets are plain XML (.xmcd), which must not end up in a file
    /// of another format. A template (.xmct) is the same XML as a worksheet.
    /// </summary>
    internal static bool SameFormat(string a, string b)
    {
        static string Format(string extension) => extension.ToLowerInvariant() is ".xmct" ? ".xmcd" : extension.ToLowerInvariant();
        return Format(a) == Format(b);
    }

    /// <summary>
    /// Throws an error that says why if the file can't be replaced now. Mathcad keeps the worksheets it has open locked, so
    /// this also finds one that was opened a moment ago. Waits briefly for programs that only read it, such as virus scanners.
    /// </summary>
    private static void CheckReplaceable(string path)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        var name = Path.GetFileName(path);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            throw new IOException($"{name} is read-only, so it can't be replaced. Nothing was changed.");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var alone = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                return;
            }
            catch (IOException ex) when (ex.HResult == sharingViolation)
            {
                if (attempt == 5)
                    throw new IOException($"{name} is open in Mathcad or another program. Close it there first (don't save), then restore. Nothing was changed.", ex);
                Thread.Sleep(100);
            }
        }
    }

    private static void AtomicWrite(string path, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the first error matters more
            throw;
        }
    }
}
