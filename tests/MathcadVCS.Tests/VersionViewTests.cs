using MathcadVCS.Core;

namespace MathcadVCS.Tests;

/// <summary>What the history windows show: wording, comparisons and marked pictures.</summary>
public class VersionViewTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly HistoryStore _store;
    private readonly WorksheetValidator _validator = new(null);
    private static readonly DateTimeOffset T0 = new(2026, 9, 1, 14, 0, 0, TimeSpan.Zero);

    public VersionViewTests() => _store = new HistoryStore(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private VersionEntry Add(TrackedFile f, byte[] bytes, int minute, VersionKind kind = VersionKind.UserSave) =>
        _store.Add(f, bytes, kind, _validator.ValidateBytes(bytes, ".xmcd"), time: T0.AddMinutes(minute))!;

    [Fact]
    public void Compares_with_the_previous_version_and_says_why_it_cannot()
    {
        var f = _store.Track(@"C:\hw\hw3.xmcd");
        var a = Add(f, Fixtures.Bytes(Fixtures.Worksheet("a")), 0);
        var b = Add(f, Fixtures.Bytes(Fixtures.Worksheet("b")), 1);
        var broken = Add(f, "<worksheet broken"u8.ToArray(), 2);
        var versions = _store.ListVersions(f);
        Assert.Equal(a.Id, VersionComparer.Previous(versions, b)!.Id);
        Assert.Null(VersionComparer.Previous(versions, a));

        var comparer = new VersionComparer(_store);
        var result = comparer.Compare(f, a, b);
        Assert.Null(result.Problem);
        Assert.NotEmpty(result.Diff!.Items);
        Assert.Same(result, comparer.Compare(f, a, b)); // remembered
        Assert.StartsWith("Can't compare", comparer.Compare(f, b, broken).Problem);
    }

    [Fact]
    public void Two_sheets_with_versions_from_the_same_moment_are_not_mixed_up()
    {
        var (f, g) = (_store.Track(@"C:\hw\hw3.xmcd"), _store.Track(@"C:\hw\hw4.xmcd"));
        var same = Fixtures.Bytes(Fixtures.Worksheet("a"));
        var (f1, f2) = (Add(f, same, 0), Add(f, Fixtures.Bytes(Fixtures.Worksheet("b")), 1));
        var (g1, g2) = (Add(g, same, 0), Add(g, Fixtures.Bytes(Fixtures.Worksheet("a", revision: "9") + "<!-- -->"), 1));
        Assert.Equal((f1.Id, f2.Id), (g1.Id, g2.Id));
        var comparer = new VersionComparer(_store);
        Assert.NotEmpty(comparer.Compare(f, f1, f2).Diff!.Items);
        Assert.Empty(comparer.Compare(g, g1, g2).Diff!.Items);
    }

    [Fact]
    public void Rows_keep_the_parts_of_a_change_apart()
    {
        static DiffRegion Eq(string text, string? error = null) => new("Equation", text, text, 0, 0, null, error);
        var rows = new WorksheetDiffResult(
        [
            new DiffItem(ChangeKind.Moved, Eq("m"), Eq("m")),
            new DiffItem(ChangeKind.Changed, Eq("F := 1"), Eq("F := x", "undefined")),
            new DiffItem(ChangeKind.Removed, new DiffRegion("Text", "Note", "Note", 0, 0, null, null), null),
        ], 4).Rows().ToList();
        Assert.Equal(new ChangeRow(ChangeKind.Changed, "Equation", "F := 1") { NewText = "F := x", Error = "undefined" }, rows[0]);
        Assert.Equal(new ChangeRow(ChangeKind.Removed, "Text", "Note"), rows[1]);
        Assert.Equal((ChangeKind.Moved, "m"), (rows[2].Kind, rows[2].Text)); // last, in one row
    }

    [Fact]
    public void Marks_only_the_pixels_that_differ()
    {
        int white = unchecked((int)0xFFFFFFFF), black = unchecked((int)0xFF000000);
        int[] after = [white, black, white];
        Assert.Equal(1, PictureDiff.Mark([white, white, white], after));
        Assert.Equal([white, unchecked((int)0xFFAC1E1E), white], after);
        Assert.StartsWith("1 pixels differ (33.3%", PictureDiff.Describe(1, 3));
        Assert.Contains("identical", PictureDiff.Describe(0, 3));
        Assert.Throws<ArgumentException>(() => PictureDiff.Mark([white], after));
    }

    [Fact]
    public void Days_and_ages_read_naturally()
    {
        var today = new DateTime(2026, 3, 1, 9, 0, 0);
        Assert.Equal("Today", VersionText.Day(today.AddHours(-9), today));
        Assert.Equal("Yesterday", VersionText.Day(today.AddHours(-10), today));
        Assert.Contains("2025", VersionText.Day(today.AddYears(-1), today));
        Assert.DoesNotContain("2026", VersionText.Day(today.AddDays(-20), today));

        var f = _store.TrackUntitled("Untitled:1", T0);
        var v = Add(f, Fixtures.Bytes(Fixtures.Worksheet("a")), 0, VersionKind.LiveExtract);
        Assert.Equal("save-free snapshot, under a minute ago", VersionText.Recovery(v, T0.AddSeconds(30)));
        Assert.Equal("save-free snapshot, 5 min ago", VersionText.Recovery(v, T0.AddMinutes(5)));
        Assert.StartsWith("Untitled:1 of ", VersionText.Sheet(f, [v]));
        Assert.Equal("Untitled:1", VersionText.Sheet(f, []));
    }
}
