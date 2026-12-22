using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class SettingsTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Save_and_load_round_trip_and_out_of_range_values_are_clamped()
    {
        var path = Path.Combine(_root, "sub", "settings.json");
        var s = new AppSettings
        {
            PollSeconds = 1, AutoSnapshotSeconds = 99_999, MaxVersionsPerFile = 3, SnapshotMethod = SnapshotMethod.SaveFree,
            WarnOnEquationErrors = false, HistoryDir = "  D:\\hist  ", LastGitExportDir = "C:\\repo",
        };
        s.Save(path);

        var back = AppSettings.Load(path);
        Assert.Equal((AppSettings.MinPollSeconds, AppSettings.MaxAutoSnapshotSeconds, AppSettings.MinVersionsPerFile),
            (back.PollSeconds, back.AutoSnapshotSeconds, back.MaxVersionsPerFile));
        Assert.Equal((SnapshotMethod.SaveFree, false, "D:\\hist", "C:\\repo"),
            (back.SnapshotMethod, back.WarnOnEquationErrors, back.HistoryDir, back.LastGitExportDir));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Missing_keys_take_defaults_and_an_old_limit_is_kept_as_written()
    {
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, """{ "MaxVersionsPerFile": 500, "PollSeconds": 7 }""");
        var s = AppSettings.Load(path);
        Assert.Equal((500, 7, 120, SnapshotMethod.Auto, true), (s.MaxVersionsPerFile, s.PollSeconds, s.AutoSnapshotSeconds, s.SnapshotMethod, s.WarnOnEquationErrors));
    }

    [Fact]
    public void Damaged_file_loads_defaults()
    {
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, "{ not json");
        Assert.Equal(2000, AppSettings.Load(path).MaxVersionsPerFile);
    }

    [Fact]
    public void Clone_is_independent_and_CopyFrom_copies_every_setting()
    {
        var a = new AppSettings
        {
            PollSeconds = 9, AutoSnapshotSeconds = 45, MaxVersionsPerFile = 321, AutoSnapshotPaused = true,
            SnapshotMethod = SnapshotMethod.SaveCopy, WarnOnEquationErrors = false, LastGitExportDir = "C:\\g",
            GitExportSelection = ExportSelection.All, GitExportPush = true, MathcadAutosaveDir = "C:\\as",
            MathcadDir = "C:\\mc", HistoryDir = "C:\\h",
        };
        var clone = a.Clone();
        clone.PollSeconds = 30;
        Assert.Equal(9, a.PollSeconds);

        var b = new AppSettings();
        b.CopyFrom(a);
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p is { CanRead: true, CanWrite: true }))
            Assert.Equal(p.GetValue(a), p.GetValue(b));
        // Every writable setting was given a non-default value above, so a new one can't be forgotten in this test.
        var defaults = new AppSettings();
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p is { CanRead: true, CanWrite: true }))
            Assert.NotEqual(p.GetValue(defaults), p.GetValue(a));
    }

    [Fact]
    public void Relative_folders_are_problems_and_empty_history_folder_means_default()
    {
        Assert.Empty(new AppSettings { MathcadDir = "C:\\anywhere" }.Problems());
        Assert.Single(new AppSettings { MathcadDir = "C:\\anywhere", HistoryDir = "history" }.Problems());
        Assert.Single(new AppSettings { MathcadDir = "C:\\anywhere", MathcadAutosaveDir = "..\\x" }.Problems());
        Assert.Single(new AppSettings { MathcadDir = "" }.Problems());
        Assert.Contains(new AppSettings { MathcadDir = _root }.Warnings(), w => w.Contains("mathcad.exe"));
    }

    [Fact]
    public void History_and_Mathcad_folder_changes_need_a_restart_others_do_not()
    {
        var before = new AppSettings();
        var after = before.Clone();
        after.PollSeconds = 10;
        after.MaxVersionsPerFile = 50;
        after.MathcadAutosaveDir = "C:\\elsewhere";
        Assert.Empty(AppSettings.ChangesNeedingRestart(before, after));

        after.HistoryDir = Path.Combine(AppSettings.DataDir, "history") + "\\"; // same folder as the default, spelled out
        Assert.Empty(AppSettings.ChangesNeedingRestart(before, after));

        after.HistoryDir = "D:\\other";
        after.MathcadDir = "D:\\Mathcad 15";
        Assert.Equal(2, AppSettings.ChangesNeedingRestart(before, after).Count);
    }

    [Fact]
    public void Defaults_keep_only_the_Git_export_choices()
    {
        var s = new AppSettings { LastGitExportDir = "D:\\repo", GitExportPush = true, GitExportSelection = ExportSelection.All, PollSeconds = 9, HistoryDir = "D:\\h", AutoSnapshotPaused = true };
        var d = s.Defaults();
        Assert.Equal(("D:\\repo", true, ExportSelection.All), (d.LastGitExportDir, d.GitExportPush, d.GitExportSelection));
        Assert.Equal((5, "", false), (d.PollSeconds, d.HistoryDir, d.AutoSnapshotPaused));
    }

    [Theory]
    [InlineData(15, "15 s")]
    [InlineData(120, "2 min")]
    [InlineData(3599, "59 min 59 s")]
    public void Durations_are_short(int seconds, string text) => Assert.Equal(text, VersionText.Duration(seconds));

    [Fact]
    public void Lowering_the_limit_counts_then_prunes_only_automatic_unpinned_versions()
    {
        var store = new HistoryStore(Path.Combine(_root, "h"), maxVersionsPerFile: 100);
        var f = store.Track(@"C:\hw\hw4.xmcd");
        var t0 = DateTimeOffset.Now;
        VersionEntry Add(string tag, VersionKind kind, int sec)
        {
            var bytes = Fixtures.Bytes(Fixtures.Worksheet(tag));
            return store.Add(f, bytes, kind, _validator.ValidateBytes(bytes, ".xmcd"), time: t0.AddSeconds(sec))!;
        }
        var save = Add("s", VersionKind.UserSave, 0);
        var pinned = Add("p", VersionKind.AutoSnapshot, 1);
        store.Annotate(f, pinned.Id, "keep", pinned: true);
        for (var i = 2; i < 30; i++) Add("a" + i, VersionKind.AutoSnapshot, i);
        Assert.Equal(30, store.ListVersions(f).Count);

        Assert.Equal(0, store.CountPrunable(100));
        Assert.Equal(20, store.CountPrunable(10));
        Assert.Equal(30, store.ListVersions(f).Count); // counting removes nothing

        store.MaxVersionsPerFile = 10;
        Assert.Equal(20, store.PruneAll());
        var left = store.ListVersions(f);
        Assert.Equal(10, left.Count);
        Assert.Contains(left, e => e.Id == save.Id);
        Assert.Contains(left, e => e.Id == pinned.Id);
        Assert.Equal(10, Directory.GetFiles(Path.Combine(f.Directory, "versions")).Length);
    }
}
