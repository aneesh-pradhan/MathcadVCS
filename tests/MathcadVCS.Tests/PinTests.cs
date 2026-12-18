using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class PinTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private VersionEntry Add(HistoryStore s, TrackedFile f, string tag, VersionKind kind, DateTimeOffset at)
    {
        var bytes = Fixtures.Bytes(Fixtures.Worksheet(tag));
        return s.Add(f, bytes, kind, _validator.ValidateBytes(bytes, ".xmcd"), time: at)!;
    }

    [Fact]
    public void Label_and_pin_are_saved_and_can_be_cleared()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\hw3.xmcd");
        var v = Add(s, f, "a", VersionKind.UserSave, DateTimeOffset.Now);

        var updated = s.Annotate(f, v.Id, "  Submitted HW3 ", pinned: true)!;
        Assert.Equal(("Submitted HW3", true), (updated.Label, updated.Pinned));
        var reread = new HistoryStore(_root).ListVersions(f).Single();
        Assert.Equal(("Submitted HW3", true), (reread.Label, reread.Pinned));
        Assert.Equal(Fixtures.Worksheet("a"), System.Text.Encoding.UTF8.GetString(s.ReadVersion(f, reread)));

        var cleared = s.Annotate(f, v.Id, "", pinned: false)!;
        Assert.Equal((null, false), (cleared.Label, cleared.Pinned));
        Assert.Null(s.Annotate(f, "no-such-version", "x", true));
    }

    [Fact]
    public void Pinned_automatic_versions_survive_cleanup()
    {
        var s = new HistoryStore(_root, maxVersionsPerFile: 10);
        var f = s.Track(@"C:\hw\hw3.xmcd");
        var t0 = DateTimeOffset.Now;
        var first = Add(s, f, "v0", VersionKind.AutoSnapshot, t0);
        s.Annotate(f, first.Id, "Before I broke it", pinned: true);
        for (var i = 1; i < 30; i++) Add(s, f, "v" + i, VersionKind.AutoSnapshot, t0.AddSeconds(i));

        var list = s.ListVersions(f);
        Assert.Equal(10, list.Count);
        Assert.Contains(list, e => e.Id == first.Id && e.Pinned && e.Label == "Before I broke it");
    }

    [Fact]
    public void Labels_survive_appends_and_compression_of_older_versions()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\hw3.xmcd");
        var t0 = DateTimeOffset.Now;
        var v = Add(s, f, "a", VersionKind.UserSave, t0);
        s.Annotate(f, v.Id, "Checkpoint", pinned: false);
        Add(s, f, "b", VersionKind.AutoSnapshot, t0.AddSeconds(1));
        s.CompressExisting();
        var kept = s.ListVersions(f).Single(e => e.Id == v.Id);
        Assert.Equal(("Checkpoint", false), (kept.Label, kept.Pinned));
    }

    [Fact]
    public void Index_lines_from_older_builds_load_unlabeled()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\hw3.xmcd");
        var v = Add(s, f, "a", VersionKind.UserSave, DateTimeOffset.Now);
        var index = Path.Combine(f.Directory, "index.jsonl");
        var line = File.ReadAllText(index);
        var old = line.Replace(",\"label\":null", "").Replace(",\"pinned\":false", "");
        Assert.NotEqual(line, old);
        Assert.DoesNotContain("label", old);
        File.WriteAllText(index, old);
        var e = s.ListVersions(f).Single();
        Assert.Equal(v.Id, e.Id);
        Assert.Equal((null, false), (e.Label, e.Pinned));
    }
}
