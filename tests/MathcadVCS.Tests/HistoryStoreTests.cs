using System.Text;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class HistoryStoreTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private VersionEntry? Add(HistoryStore s, TrackedFile f, string text, VersionKind kind = VersionKind.AutoSnapshot, DateTimeOffset? at = null)
    {
        var bytes = Fixtures.Bytes(text);
        return s.Add(f, bytes, kind, _validator.ValidateBytes(bytes, ".xmcd"), time: at);
    }

    [Fact]
    public void Stores_and_lists_newest_first()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        var t0 = DateTimeOffset.Now;
        Add(s, f, Fixtures.Worksheet("a"), at: t0);
        Add(s, f, Fixtures.Worksheet("b"), VersionKind.UserSave, at: t0.AddSeconds(1));
        var list = s.ListVersions(f);
        Assert.Equal(2, list.Count);
        Assert.Equal(VersionKind.UserSave, list[0].Kind);
        Assert.Equal(Fixtures.Worksheet("b"), Encoding.UTF8.GetString(s.ReadVersion(f, list[0])));
    }

    [Fact]
    public void Skips_duplicate_content_even_if_mathcad_rewrote_identity_and_digest()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        Assert.NotNull(Add(s, f, Fixtures.Worksheet("a", revision: "1", versionId: "AAAA")));
        Assert.Null(Add(s, f, Fixtures.Worksheet("a", revision: "2", versionId: "BBBB")));
        Assert.NotNull(Add(s, f, Fixtures.Worksheet("changed")));
        Assert.Equal(2, s.ListVersions(f).Count);
    }

    [Fact]
    public void Tracks_files_by_path_and_survives_reopen()
    {
        var s = new HistoryStore(_root);
        var a = s.Track(@"C:\hw\lab1.xmcd");
        var b = s.Track(@"D:\other\lab1.xmcd");
        Assert.NotEqual(a.Key, b.Key);
        Add(s, a, Fixtures.Worksheet());

        var reopened = new HistoryStore(_root);
        var tracked = reopened.ListTracked();
        Assert.Equal(2, tracked.Count);
        Assert.Single(reopened.ListVersions(tracked.Single(t => t.SourcePath == @"C:\hw\lab1.xmcd")));
    }

    [Fact]
    public void Untitled_sheets_get_a_safe_key()
    {
        var s = new HistoryStore(_root);
        var f = s.Track("Untitled:1");
        Assert.DoesNotContain(':', f.Key);
        Assert.NotNull(Add(s, f, Fixtures.Worksheet()));
        Assert.EndsWith(".xmcd", s.ListVersions(f)[0].FileName);
    }

    [Fact]
    public void Ignores_torn_last_index_line()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        Add(s, f, Fixtures.Worksheet());
        File.AppendAllText(Path.Combine(f.Directory, "index.jsonl"), "{\"id\":\"partial");
        Assert.Single(s.ListVersions(f));
    }

    [Fact]
    public void A_save_of_what_a_snapshot_holds_is_still_recorded_as_a_save()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        var t = DateTimeOffset.Now.AddHours(-1);
        Add(s, f, Fixtures.Worksheet("a"), VersionKind.AutoSnapshot, t);
        Assert.NotNull(Add(s, f, Fixtures.Worksheet("a"), VersionKind.UserSave, t.AddMinutes(1)));
        Assert.Null(Add(s, f, Fixtures.Worksheet("a"), VersionKind.UserSave, t.AddMinutes(2)));
        Assert.Null(Add(s, f, Fixtures.Worksheet("a"), VersionKind.AutoSnapshot, t.AddMinutes(3)));
        Assert.Equal(VersionKind.UserSave, s.Latest(f)!.Kind);
    }

    [Fact]
    public void Prunes_old_auto_snapshots_but_keeps_user_saves()
    {
        var s = new HistoryStore(_root, maxVersionsPerFile: 3);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        var t = DateTimeOffset.Now.AddHours(-1);
        Add(s, f, Fixtures.Worksheet("save"), VersionKind.UserSave, t);
        for (var i = 0; i < 5; i++) Add(s, f, Fixtures.Worksheet($"auto{i}"), at: t.AddMinutes(i + 1));
        var list = s.ListVersions(f);
        Assert.Equal(3, list.Count);
        Assert.Contains(list, v => v.Kind == VersionKind.UserSave);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(f.Directory, "versions")).Length);
    }

    [Fact]
    public void Latest_good_skips_corrupt_versions()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        var t = DateTimeOffset.Now;
        Add(s, f, Fixtures.Worksheet("good"), at: t);
        Add(s, f, Fixtures.Worksheet("bad")[..50], VersionKind.UserSave, t.AddSeconds(1));
        Assert.False(s.Latest(f)!.IsGood);
        Assert.Equal(Fixtures.Worksheet("good"), Encoding.UTF8.GetString(s.ReadVersion(f, s.LatestGood(f)!)));
    }
    [Fact]
    public void Same_content_with_new_equation_errors_is_stored_again()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        var bytes = Fixtures.Bytes(Fixtures.Worksheet("a"));
        var v = _validator.ValidateBytes(bytes, ".xmcd");
        Assert.NotNull(s.Add(f, bytes, VersionKind.AutoSnapshot, v, regionErrors: []));
        Assert.Null(s.Add(f, bytes, VersionKind.AutoSnapshot, v, regionErrors: []));
        var flagged = s.Add(f, bytes, VersionKind.LiveExtract, v, regionErrors: ["Region at (1, 2): undefined variable: x"]);
        Assert.NotNull(flagged);
        Assert.Equal(["Region at (1, 2): undefined variable: x"], s.Latest(f)!.RegionErrors);
        Assert.Null(s.Add(f, bytes, VersionKind.Baseline, v)); // the file as opened still dedups on content
    }

    [Fact]
    public void Extension_override_names_the_stored_file()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\legacy.mcd");
        var bytes = Fixtures.Bytes(Fixtures.Worksheet("a"));
        var e = s.Add(f, bytes, VersionKind.AutoSnapshot, _validator.ValidateBytes(bytes, ".xmcd"), extension: ".xmcd")!;
        Assert.Equal("legacy.xmcd", e.FileName);
        Assert.Contains(".xmcd", s.VersionPath(f, e));
    }

    [Fact]
    public void Pruning_drops_old_save_free_snapshots_and_autosave_copies_but_keeps_saves()
    {
        var s = new HistoryStore(_root, maxVersionsPerFile: 10);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        var t0 = DateTimeOffset.Now;
        Add(s, f, Fixtures.Worksheet("save"), VersionKind.UserSave, t0);
        for (var i = 0; i < 15; i++)
            Add(s, f, Fixtures.Worksheet("v" + i), i % 2 == 0 ? VersionKind.LiveExtract : VersionKind.MathcadAutosave, t0.AddSeconds(i + 1));
        var list = s.ListVersions(f);
        Assert.Equal(10, list.Count);
        Assert.Contains(list, e => e.Kind == VersionKind.UserSave);
    }
}

public class RestoreServiceTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Restore_overwrites_original_and_keeps_pre_restore_copy()
    {
        var validator = new WorksheetValidator(null);
        var store = new HistoryStore(Path.Combine(_root, "history"));
        var original = Path.Combine(_root, "lab.xmcd");
        File.WriteAllText(original, Fixtures.Worksheet("corrupted")[..60]);

        var f = store.Track(original);
        var good = Fixtures.Bytes(Fixtures.Worksheet("good"));
        var v = store.Add(f, good, VersionKind.AutoSnapshot, validator.ValidateBytes(good, ".xmcd"))!;

        new RestoreService(store, validator).RestoreToOriginal(f, v);

        Assert.Equal(good, File.ReadAllBytes(original));
        var pre = store.ListVersions(f).Single(e => e.Kind == VersionKind.PreRestore);
        Assert.Equal(ValidationStatus.Malformed, pre.Status);
        Assert.Equal(Fixtures.Worksheet("corrupted")[..60], Encoding.UTF8.GetString(store.ReadVersion(f, pre)));
    }

    [Fact]
    public void Restore_refuses_untitled()
    {
        var validator = new WorksheetValidator(null);
        var store = new HistoryStore(Path.Combine(_root, "history"));
        var f = store.Track("Untitled:3");
        var b = Fixtures.Bytes(Fixtures.Worksheet());
        var v = store.Add(f, b, VersionKind.AutoSnapshot, validator.ValidateBytes(b, ".xmcd"))!;
        Assert.Throws<InvalidOperationException>(() => new RestoreService(store, validator).RestoreToOriginal(f, v));
    }

}
