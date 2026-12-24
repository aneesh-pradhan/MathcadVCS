using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MathcadVCS.Core;

public enum ExportSelection
{
    /// <summary>Your saves, the file as first opened, manual snapshots, and any labeled or pinned version.</summary>
    SavesAndLabeled,
    /// <summary>Every readable version, automatic snapshots included.</summary>
    All,
}

public sealed record GitExportOptions(string RepoDir, ExportSelection Selection = ExportSelection.SavesAndLabeled, bool Push = false);

public sealed record GitExportResult(string RepoDir, string PathInRepo, int Committed, int Unchanged, int SkippedUnreadable,
    int Tagged, bool Initialized, string? PushedTo)
{
    public string Summary =>
        (Committed == 0 ? "Already up to date." : $"{Committed} new commit{(Committed == 1 ? "" : "s")} for {PathInRepo}.") +
        (Tagged > 0 ? $" {Tagged} tag{(Tagged == 1 ? "" : "s")} for labeled versions." : "") +
        (SkippedUnreadable > 0 ? $" {SkippedUnreadable} unreadable (corrupt) version{(SkippedUnreadable == 1 ? " was" : "s were")} left out." : "") +
        (Initialized ? " (Created a new repository.)" : "") +
        (PushedTo is not null ? $" Pushed to {PushedTo}." : "");
}

public sealed class GitException(string message) : Exception(message);

/// <summary>
/// Exports a worksheet's history into a Git repository: each chosen version becomes one commit of the worksheet file,
/// dated when the version was made, with the equation-level changes in the message. Exporting again adds only versions
/// newer than the last one exported (found through a "MathcadVCS-Version" trailer in the commits, so nothing else
/// needs to be remembered). Labeled versions get a tag. Uses the git on PATH and the user's own git configuration
/// (identity, signing).
/// </summary>
public sealed partial class GitExporter(HistoryStore store, string gitExe = "git", IReadOnlyDictionary<string, string>? environment = null)
{
    public const string Trailer = "MathcadVCS-Version";

    public static bool IsGitAvailable(string gitExe = "git")
    {
        try { return new GitExporter(null!, gitExe).Run(Path.GetTempPath(), ["--version"]).StartsWith("git version", StringComparison.Ordinal); }
        catch (GitException) { return false; }
    }

    /// <summary>The remote a push would go to ("origin" if present), as "name (url)", or null if the repo has none.</summary>
    public string? DescribeRemote(string repoDir)
    {
        if (!Directory.Exists(repoDir) || !IsInsideRepo(repoDir)) return null;
        var name = PickRemote(repoDir);
        if (name is null) return null;
        var url = TryRun(repoDir, ["remote", "get-url", name])?.Trim();
        return url is { Length: > 0 } ? $"{name} ({url})" : name;
    }

    public static bool Selected(VersionEntry v, ExportSelection selection) =>
        selection == ExportSelection.All ||
        v.Kind is VersionKind.UserSave or VersionKind.Baseline or VersionKind.ManualSnapshot ||
        v.Label is not null || v.Pinned;

    public GitExportResult Export(TrackedFile file, GitExportOptions options, IProgress<string>? progress = null, CancellationToken cancel = default)
    {
        var repo = Path.GetFullPath(options.RepoDir);
        Directory.CreateDirectory(repo);
        var initialized = false;
        if (!IsInsideRepo(repo))
        {
            Run(repo, ["init", "-q"]);
            initialized = true;
        }
        var top = Run(repo, ["rev-parse", "--show-toplevel"]).Trim().Replace('/', Path.DirectorySeparatorChar);
        var fileName = SafeFileName(file);
        var pathInRepo = Path.GetRelativePath(top, Path.Combine(repo, fileName)).Replace('\\', '/');

        var exported = ExportedVersions(top, file.Key);
        var all = store.ListVersions(file).OrderBy(v => v.Time).ToList();
        var lastExportedTime = all.Where(v => exported.ContainsKey(v.Id)).Select(v => (DateTimeOffset?)v.Time).Max();
        var previous = all.LastOrDefault(v => exported.ContainsKey(v.Id));
        var todo = all.Where(v => !exported.ContainsKey(v.Id) && (lastExportedTime is null || v.Time > lastExportedTime) &&
                                  Selected(v, options.Selection)).ToList();

        EnsureAttributes(top, todo.FirstOrDefault(v => !v.IsDamaged)?.Time);

        int committed = 0, unchanged = 0, unreadable = 0;
        foreach (var v in todo)
        {
            cancel.ThrowIfCancellationRequested();
            if (v.IsDamaged) { unreadable++; continue; }
            progress?.Report($"Committing {v.Time.LocalDateTime:g} ({committed + 1} of {todo.Count})…");
            var bytes = store.ReadVersion(file, v);
            // A version in another format than the sheet gets a file of its own: lab.xmcdz.xmcd next to lab.xmcdz. Not lab.xmcd,
            // which may be another sheet.
            var format = Path.GetExtension(v.FileName);
            var path = RestoreService.SameFormat(format, Path.GetExtension(fileName)) ? pathInRepo : pathInRepo + format.ToLowerInvariant();
            var fullPath = Path.Combine(top, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllBytes(fullPath, bytes);
            Run(top, ["add", "--", path]);
            if (TryRun(top, ["diff", "--cached", "--quiet", "--", path]) is not null) // exit 0: nothing staged
            {
                unchanged++; // same bytes as the last commit of this file
                continue;
            }
            var message = Message(file, v, previous, bytes);
            var msgFile = Path.Combine(Path.GetTempPath(), $"mathcadvcs-commit-{Guid.NewGuid():N}.txt");
            File.WriteAllText(msgFile, message, new UTF8Encoding(false));
            try
            {
                Run(top, ["commit", "-q", "-F", msgFile, "--", path], CommitDates(v.Time));
            }
            finally { File.Delete(msgFile); }
            committed++;
            previous = v;
        }

        cancel.ThrowIfCancellationRequested();
        // Tag labeled versions (including ones exported earlier and labeled since).
        var tagged = 0;
        var commits = ExportedVersions(top, file.Key);
        foreach (var v in all.Where(v => v.Label is not null && commits.ContainsKey(v.Id)))
        {
            var tag = TagName(file, v.Label!);
            var existing = TryRun(top, ["rev-parse", "-q", "--verify", $"refs/tags/{tag}^{{commit}}"])?.Trim();
            if (existing == commits[v.Id]) continue;
            Run(top, ["tag", "-f", "-a", tag, "-m", v.Label!, commits[v.Id]]);
            tagged++;
        }

        string? pushedTo = null;
        if (options.Push)
        {
            cancel.ThrowIfCancellationRequested();
            var remote = PickRemote(top) ?? throw new GitException("This repository has no remote to push to. Add one with \"git remote add origin <url>\".");
            progress?.Report($"Pushing to {remote}…");
            var hasUpstream = TryRun(top, ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"]) is not null;
            Run(top, hasUpstream ? ["push", "-q", remote, "HEAD"] : ["push", "-q", "-u", remote, "HEAD"], timeout: TimeSpan.FromMinutes(3));
            if (all.Any(v => v.Label is not null && commits.ContainsKey(v.Id)))
                Run(top, ["push", "-q", remote, "--tags"], timeout: TimeSpan.FromMinutes(3));
            pushedTo = DescribeRemote(top);
        }

        return new GitExportResult(top, pathInRepo, committed, unchanged, unreadable, tagged, initialized, pushedTo);
    }

    private string Message(TrackedFile file, VersionEntry v, VersionEntry? previous, byte[] bytes)
    {
        var sb = new StringBuilder();
        var kind = v.Kind switch
        {
            VersionKind.UserSave => "Save",
            VersionKind.Baseline => "As opened",
            VersionKind.ManualSnapshot => "Manual snapshot",
            VersionKind.AutoSnapshot => "Auto snapshot",
            VersionKind.LiveExtract => "Save-free snapshot",
            VersionKind.PreRestore => "Before restore",
            VersionKind.MathcadAutosave => "Mathcad autosave",
            _ => v.Kind.ToString(),
        };
        sb.Append(v.Label is not null ? $"{kind}: {v.Label}" : $"{kind} of {file.DisplayName}").Append("\n\n");

        var changes = ChangeLines(file, v, previous, bytes);
        foreach (var line in changes.Take(60)) sb.Append(line).Append('\n');
        if (changes.Count > 60) sb.Append($"… and {changes.Count - 60} more\n");
        if (v.RegionErrors.Count > 0) sb.Append($"\nEquation errors at the time: {string.Join("; ", v.RegionErrors.Take(5))}\n");
        if (v.Note is { Length: > 0 } note) sb.Append($"\n{note}\n");
        sb.Append($"\nVersion recorded {v.Time:yyyy-MM-dd HH:mm:ss zzz}; {(v.IsUncheckable ? "this file type can't be checked for damage" : $"integrity check: {v.Status}")}.\n");
        sb.Append($"\n{Trailer}: {file.Key}/{v.Id}\n");
        return sb.ToString();
    }

    private List<string> ChangeLines(TrackedFile file, VersionEntry v, VersionEntry? previous, byte[] bytes)
    {
        try
        {
            var now = WorksheetValidator.ReadWorksheetXml(bytes, Path.GetExtension(v.FileName));
            if (now is null) return [];
            if (previous is null)
            {
                var regions = WorksheetDiff.ReadRegions(now);
                return [$"First exported version: {regions.Count(r => r.Kind == "Equation")} equation(s), {regions.Count(r => r.Kind == "Text")} text region(s)."];
            }
            var before = WorksheetValidator.ReadWorksheetXml(store.ReadVersion(file, previous), Path.GetExtension(previous.FileName));
            if (before is null) return [];
            var diff = WorksheetDiff.Compare(before, now);
            return [diff.Summary, .. diff.Lines()];
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException or IOException)
        {
            return [];
        }
    }

    /// <summary>Version ids already exported for this sheet, mapped to their commit hashes.</summary>
    private Dictionary<string, string> ExportedVersions(string repo, string fileKey)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!HasCommits(repo)) return map;
        var log = Run(repo, ["log", "--all", $"--format=%H%x09%(trailers:key={Trailer},valueonly,separator=%x2C)"]);
        foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t', 2);
            if (parts.Length < 2) continue;
            foreach (var value in parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var slash = value.LastIndexOf('/');
                if (slash > 0 && value[..slash] == fileKey) map.TryAdd(value[(slash + 1)..], parts[0]);
            }
        }
        return map;
    }

    /// <summary>
    /// Mathcad files must reach the repository byte for byte (their MD5 digest covers the line endings), so they are
    /// marked -text to stop line-ending conversion, while still diffing as text. The commit takes the date of the first version
    /// exported after it, so the history stays in date order.
    /// </summary>
    private void EnsureAttributes(string top, DateTimeOffset? date)
    {
        var path = Path.Combine(top, ".gitattributes");
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        if (existing.Contains("*.xmcd ", StringComparison.Ordinal)) return;
        var add = (existing.Length > 0 && !existing.EndsWith('\n') ? "\n" : "") +
                  "# Mathcad worksheets: keep bytes exact (the file's digest covers line endings), diff as text.\n" +
                  "*.xmcd -text diff\n*.xmct -text diff\n*.xmcdz binary\n*.mcd binary\n";
        File.AppendAllText(path, add);
        Run(top, ["add", "--", ".gitattributes"]);
        Run(top, ["commit", "-q", "-m", "Add .gitattributes for Mathcad worksheets", "--", ".gitattributes"],
            date is { } d ? CommitDates(d) : null);
    }

    private static Dictionary<string, string> CommitDates(DateTimeOffset time)
    {
        var date = time.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        return new() { ["GIT_AUTHOR_DATE"] = date, ["GIT_COMMITTER_DATE"] = date };
    }

    private bool IsInsideRepo(string dir) => TryRun(dir, ["rev-parse", "--is-inside-work-tree"])?.Trim() == "true";

    private bool HasCommits(string repo) => TryRun(repo, ["rev-parse", "-q", "--verify", "HEAD"]) is not null;

    private string? PickRemote(string repo)
    {
        var remotes = (TryRun(repo, ["remote"]) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return remotes.Contains("origin") ? "origin" : remotes.FirstOrDefault();
    }

    private static string SafeFileName(TrackedFile file)
    {
        var name = Path.GetFileName(file.SourcePath);
        if (string.IsNullOrEmpty(name) || (RestoreService.IsUntitled(file.SourcePath) && !SampleHistory.IsSample(file))) name = file.SourcePath + ".xmcd";
        name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return Path.HasExtension(name) ? name : name + ".xmcd";
    }

    private static string TagName(TrackedFile file, string label)
    {
        var stem = Path.GetFileNameWithoutExtension(SafeFileName(file));
        var raw = $"{stem}-{label}";
        var cleaned = TagUnsafe().Replace(raw.Trim(), "-").Trim('-', '.', '/');
        cleaned = Regex.Replace(cleaned, "-{2,}", "-").Replace("..", ".");
        if (cleaned.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[..^5];
        return cleaned.Length == 0 ? "labeled" : cleaned;
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]+")]
    private static partial Regex TagUnsafe();

    private string? TryRun(string dir, IReadOnlyList<string> args)
    {
        try { return Run(dir, args); }
        catch (GitException) { return null; }
    }

    private string Run(string dir, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env = null, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(gitExe)
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0"; // never hang waiting for a password prompt
        if (environment is not null) foreach (var (k, v) in environment) psi.Environment[k] = v;
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;

        using var p = Start(psi);
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout ?? TimeSpan.FromSeconds(60)))
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            throw new GitException($"git {args[0]} timed out.");
        }
        p.WaitForExit();
        if (p.ExitCode != 0)
        {
            var err = stderr.Result.Trim();
            throw new GitException($"git {string.Join(' ', args.Take(2))} failed: {(err.Length > 0 ? err : $"exit code {p.ExitCode}")}");
        }
        return stdout.Result;
    }

    private static Process Start(ProcessStartInfo psi)
    {
        try { return Process.Start(psi) ?? throw new GitException("Could not start git."); }
        catch (System.ComponentModel.Win32Exception ex) { throw new GitException($"Git could not be started. Is Git for Windows installed? ({ex.Message})"); }
    }
}
