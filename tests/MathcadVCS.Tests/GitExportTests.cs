using System.Diagnostics;
using System.Text;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

/// <summary>Runs the real git, with an isolated configuration (no global settings, no signing).</summary>
public class GitExportTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);
    private readonly Dictionary<string, string> _env;
    private readonly HistoryStore _store;
    private readonly TrackedFile _file;
    private readonly DateTimeOffset _t0 = new(2026, 9, 1, 14, 0, 0, TimeSpan.FromHours(-7));

    public GitExportTests()
    {
        var config = Path.Combine(_root, "gitconfig");
        File.WriteAllText(config, "[user]\n\tname = Test Student\n\temail = student@example.com\n[init]\n\tdefaultBranch = main\n");
        _env = new() { ["GIT_CONFIG_GLOBAL"] = config, ["GIT_CONFIG_NOSYSTEM"] = "1" };
        _store = new HistoryStore(Path.Combine(_root, "history"));
        _file = _store.Track(@"C:\hw\hw3.xmcd");
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private GitExporter Exporter() => new(_store, environment: _env);
    private string Repo => Path.Combine(_root, "repo");

    private VersionEntry Add(string variable, VersionKind kind, int minutes, bool corrupt = false)
    {
        var text = Fixtures.Worksheet(variable, revision: minutes.ToString());
        if (corrupt) text = text[..200];
        var bytes = Fixtures.Bytes(text);
        return _store.Add(_file, bytes, kind, _validator.ValidateBytes(bytes, ".xmcd"), time: _t0.AddMinutes(minutes))!;
    }

    private string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = Repo, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in _env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {p.StandardError.ReadToEnd()}");
        return output;
    }

    [Fact]
    public void Exports_saves_and_labeled_versions_as_dated_commits()
    {
        Add("a", VersionKind.Baseline, 0);
        Add("b", VersionKind.AutoSnapshot, 2);
        Add("c", VersionKind.UserSave, 4);
        var labeled = Add("d", VersionKind.AutoSnapshot, 6);
        _store.Annotate(_file, labeled.Id, "Submitted HW3", pinned: true);
        Add("e", VersionKind.AutoSnapshot, 8);

        var result = Exporter().Export(_file, new GitExportOptions(Repo));

        Assert.True(result.Initialized);
        Assert.Equal((3, 1), (result.Committed, result.Tagged));
        Assert.Equal("hw3.xmcd", result.PathInRepo);
        var subjects = Git("log", "--reverse", "--format=%s|%aI", "--", "hw3.xmcd").Trim().Split('\n');
        Assert.Equal(new[]
        {
            "As opened of hw3.xmcd|2026-09-01T14:00:00-07:00",
            "Save of hw3.xmcd|2026-09-01T14:04:00-07:00",
            "Auto snapshot: Submitted HW3|2026-09-01T14:06:00-07:00",
        }, subjects);
        // The committed file is byte-for-byte the stored version, CRLF and digest intact.
        Assert.Equal(Fixtures.Bytes(Fixtures.Worksheet("d", revision: "6")), File.ReadAllBytes(Path.Combine(Repo, "hw3.xmcd")));
        Assert.Equal(Fixtures.Worksheet("d", revision: "6"), Git("show", "HEAD:hw3.xmcd"));
        Assert.Contains("~ c   →   d", Git("log", "-1", "--format=%B"));
        Assert.Equal(Git("rev-parse", "HEAD").Trim(), Git("rev-parse", "hw3-Submitted-HW3^{commit}").Trim());
        Assert.Contains("*.xmcd -text diff", File.ReadAllText(Path.Combine(Repo, ".gitattributes")));
    }

    [Fact]
    public void Gitattributes_commit_is_dated_like_the_first_exported_version()
    {
        Add("a", VersionKind.UserSave, 0, corrupt: true); // never exported, so it doesn't set the date
        Add("b", VersionKind.UserSave, 5);
        Add("c", VersionKind.UserSave, 10);

        Exporter().Export(_file, new GitExportOptions(Repo));

        Assert.Equal("2026-09-01T14:05:00-07:00|2026-09-01T14:05:00-07:00",
            Git("log", "--format=%aI|%cI", "--", ".gitattributes").Trim());
        Assert.Equal(new[] { "Add .gitattributes for Mathcad worksheets", "Save of hw3.xmcd", "Save of hw3.xmcd" },
            Git("log", "--reverse", "--format=%s").Trim().Split('\n'));
    }

    [Fact]
    public void Exporting_again_adds_only_newer_versions()
    {
        Add("a", VersionKind.UserSave, 0);
        Add("b", VersionKind.UserSave, 5);
        Assert.Equal(2, Exporter().Export(_file, new GitExportOptions(Repo)).Committed);

        var again = Exporter().Export(_file, new GitExportOptions(Repo));
        Assert.Equal(0, again.Committed);
        Assert.Equal("Already up to date.", again.Summary);

        Add("c", VersionKind.UserSave, 10);
        Assert.Equal(1, Exporter().Export(_file, new GitExportOptions(Repo)).Committed);
        Assert.Equal(4, Git("rev-list", "--count", "HEAD").Trim() is var n ? int.Parse(n) : 0); // .gitattributes + 3
    }

    [Fact]
    public void All_versions_mode_includes_snapshots_but_never_corrupt_files()
    {
        Add("a", VersionKind.UserSave, 0);
        Add("b", VersionKind.AutoSnapshot, 2);
        Add("c", VersionKind.UserSave, 4, corrupt: true);
        Add("d", VersionKind.LiveExtract, 6);

        var result = Exporter().Export(_file, new GitExportOptions(Repo, ExportSelection.All));

        Assert.Equal((3, 1), (result.Committed, result.SkippedUnreadable));
        Assert.Contains("unreadable", result.Summary);
    }

    [Fact]
    public void A_version_in_another_format_gets_a_file_of_its_own()
    {
        VersionEntry AddTo(TrackedFile file, string content, string extension, VersionKind kind, int minutes) =>
            _store.Add(file, Fixtures.Bytes(content), kind, new(ValidationStatus.Valid, []), time: _t0.AddMinutes(minutes), extension: extension)!;
        var zipped = _store.Track(@"C:\hw\lab.xmcdz");
        var (zip1, live, zip2) = ("zip one", Fixtures.Worksheet("live"), "zip two");
        AddTo(zipped, zip1, ".xmcdz", VersionKind.UserSave, 0);
        AddTo(zipped, live, ".xmcd", VersionKind.LiveExtract, 5); // save-free snapshots are plain XML
        AddTo(zipped, zip2, ".XMCDZ", VersionKind.UserSave, 10);
        var other = _store.Track(@"C:\hw\lab.xmcd");             // a different sheet, exported to the same folder
        AddTo(other, Fixtures.Worksheet("other"), ".xmcd", VersionKind.UserSave, 0);
        var all = new GitExportOptions(Repo, ExportSelection.All);

        Assert.Equal(3, Exporter().Export(zipped, all).Committed);
        Assert.Equal(1, Exporter().Export(other, all).Committed);

        Assert.Equal(zip2, Git("show", "HEAD:lab.xmcdz"));
        Assert.Equal(live, Git("show", "HEAD:lab.xmcdz.xmcd"));
        Assert.Equal(Fixtures.Worksheet("other"), Git("show", "HEAD:lab.xmcd"));
        Assert.Equal("2", Git("rev-list", "--count", "HEAD", "--", "lab.xmcdz").Trim());
        Assert.Equal("", Git("status", "--porcelain").Trim());
        Assert.Equal("Already up to date.", Exporter().Export(zipped, all).Summary);
    }

    [Fact]
    public void Old_mcd_files_are_exported_but_not_an_empty_one()
    {
        var old = _store.Track(@"C:\hw\old.mcd");
        void Save(string content, int minutes)
        {
            var bytes = Fixtures.Bytes(content);
            _store.Add(old, bytes, VersionKind.UserSave, _validator.ValidateBytes(bytes, ".mcd"), time: _t0.AddMinutes(minutes));
        }
        Save("", 0);
        Save(".MCAD one\r\n", 5);
        Save(".MCAD two\r\n", 10);

        var result = Exporter().Export(old, new GitExportOptions(Repo));

        Assert.Equal((2, 1), (result.Committed, result.SkippedUnreadable));
        Assert.Equal(".MCAD two\r\n", Git("show", "HEAD:old.mcd")); // line endings kept
        Assert.Contains("this file type can't be checked for damage", Git("log", "-1", "--format=%B"));
        Assert.Equal("2026-09-01T14:05:00-07:00", Git("log", "--format=%aI", "--", ".gitattributes").Trim());
    }

    [Fact]
    public void A_template_keeps_its_name_as_its_snapshots_have_the_same_format()
    {
        var template = _store.Track(@"C:\hw\report.xmct");
        _store.Add(template, Fixtures.Bytes(Fixtures.Worksheet("a")), VersionKind.UserSave, new(ValidationStatus.Valid, []), time: _t0, extension: ".xmcd");
        Exporter().Export(template, new GitExportOptions(Repo));
        Assert.Equal(Fixtures.Worksheet("a"), Git("show", "HEAD:report.xmct"));
    }

    [Fact]
    public void A_label_added_after_export_is_tagged_next_time()
    {
        var v = Add("a", VersionKind.UserSave, 0);
        Exporter().Export(_file, new GitExportOptions(Repo));
        _store.Annotate(_file, v.Id, "Final answer", pinned: true);

        var result = Exporter().Export(_file, new GitExportOptions(Repo));

        Assert.Equal((0, 1), (result.Committed, result.Tagged));
        Assert.Equal("Final answer", Git("tag", "-l", "--format=%(contents:subject)", "hw3-Final-answer").Trim());
    }

    [Fact]
    public void Exports_into_an_existing_repo_and_pushes_to_its_remote()
    {
        var remote = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(Repo);
        Git("init", "-q");
        Git("init", "-q", "--bare", remote);
        Git("remote", "add", "origin", remote);
        File.WriteAllText(Path.Combine(Repo, "notes.txt"), "mine\n");
        Git("add", "notes.txt");
        Git("commit", "-q", "-m", "My own commit");
        File.WriteAllText(Path.Combine(Repo, "notes.txt"), "uncommitted edit\n"); // must not be swept into exports
        var v = Add("a", VersionKind.UserSave, 0);
        _store.Annotate(_file, v.Id, "Submitted", pinned: true);

        Assert.StartsWith("origin", Exporter().DescribeRemote(Repo));
        var result = Exporter().Export(_file, new GitExportOptions(Repo, Push: true));

        Assert.False(result.Initialized);
        Assert.NotNull(result.PushedTo);
        Assert.Equal(Git("rev-parse", "HEAD").Trim(), Git("--git-dir", remote, "rev-parse", "main").Trim());
        Assert.NotEmpty(Git("--git-dir", remote, "tag", "-l", "hw3-Submitted").Trim());
        Assert.Contains("notes.txt", Git("status", "--porcelain")); // still uncommitted
    }

    [Fact]
    public void Git_is_found()
    {
        Assert.True(GitExporter.IsGitAvailable());
        Assert.False(GitExporter.IsGitAvailable(Path.Combine(_root, "no-such-git.exe")));
    }

    private sealed class Now(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    [Fact]
    public void Stopping_during_the_last_commit_keeps_it_but_does_not_push()
    {
        var remote = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(Repo);
        Git("init", "-q");
        Git("init", "-q", "--bare", remote);
        Git("remote", "add", "origin", remote);
        Add("a", VersionKind.UserSave, 0);
        using var stop = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() =>
            Exporter().Export(_file, new GitExportOptions(Repo, Push: true), new Now(_ => stop.Cancel()), stop.Token));

        Assert.Equal("1", Git("rev-list", "--count", "HEAD", "--", "hw3.xmcd").Trim());
        Assert.Equal("", Git("ls-remote", "origin").Trim());
    }

    [Fact]
    public void A_missing_git_is_reported_as_such()
    {
        Assert.False(GitExporter.IsGitAvailable("no-such-git"));
        var ex = Assert.Throws<GitException>(() => new GitExporter(_store, "no-such-git").Export(_file, new GitExportOptions(Repo)));
        Assert.Contains("Git for Windows", ex.Message);
        Assert.Null(new GitExporter(_store, "no-such-git").DescribeRemote(_root));
    }
}
