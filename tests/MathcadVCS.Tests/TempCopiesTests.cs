using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class TempCopiesTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);
    private readonly HistoryStore _store;
    private readonly string _temp;
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    public TempCopiesTests()
    {
        _store = new HistoryStore(Path.Combine(_root, "history"));
        _temp = Path.Combine(_root, "temp");
        Directory.CreateDirectory(_temp);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Copy(string name, int daysOld)
    {
        var path = Path.Combine(_temp, name);
        File.WriteAllBytes(path, Fixtures.Bytes(Fixtures.Worksheet(name)));
        File.SetLastWriteTimeUtc(path, Now.AddDays(-daysOld));
        return path;
    }

    /// <summary>The copy was opened in Mathcad, which makes MathcadVCS track it.</summary>
    private TrackedFile Opened(string path, params VersionKind[] later)
    {
        var f = _store.Track(path);
        var kinds = new[] { VersionKind.Baseline }.Concat(later).ToList();
        for (var i = 0; i < kinds.Count; i++)
        {
            var bytes = Fixtures.Bytes(Fixtures.Worksheet($"v{i}"));
            _store.Add(f, bytes, kinds[i], _validator.ValidateBytes(bytes, ".xmcd"), time: DateTimeOffset.Now.AddSeconds(i));
        }
        return f;
    }

    private int Clean(params string[] open) => TempCopies.Clean(_temp, _store, open, Now, TimeSpan.FromDays(7));

    [Fact]
    public void Deletes_old_copies_and_keeps_recent_ones()
    {
        var old = Copy("lab1 (2026-12-01 10.00.00 UserSave).xmcd", daysOld: 10);
        var picture = Copy("picture-0123.png", daysOld: 8);
        var recent = Copy("lab1 (2026-12-18 10.00.00 UserSave).xmcd", daysOld: 2);

        Assert.Equal(2, Clean());

        Assert.False(File.Exists(old));
        Assert.False(File.Exists(picture));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void Keeps_a_copy_open_in_Mathcad()
    {
        var open = Copy("hw3 (old).xmcd", daysOld: 30);
        Assert.Equal(0, Clean(open.ToUpperInvariant()));
        Assert.True(File.Exists(open));
    }

    [Fact]
    public void Keeps_a_copy_someone_worked_in_and_its_history()
    {
        var saved = Copy("recovered (save).xmcd", daysOld: 30);
        var savedHistory = Opened(saved, VersionKind.UserSave);
        var edited = Copy("recovered (snapshot).xmcd", daysOld: 30);
        Opened(edited, VersionKind.AutoSnapshot);

        Assert.Equal(0, Clean());

        Assert.True(File.Exists(saved));
        Assert.True(File.Exists(edited));
        Assert.Equal(2, _store.ListVersions(savedHistory).Count);
        Assert.Equal(2, _store.ListTracked().Count);
    }

    [Fact]
    public void Removes_the_history_of_a_copy_that_was_only_looked_at()
    {
        var viewed = Copy("lab1 (viewed).xmcd", daysOld: 9);
        Opened(viewed);
        var elsewhere = _store.Track(Path.Combine(_root, "work", "lab1.xmcd"));

        Assert.Equal(1, Clean());

        Assert.False(File.Exists(viewed));
        Assert.Equal([elsewhere.Key], _store.ListTracked().Select(t => t.Key));
    }

    [Fact]
    public void Removes_histories_of_looked_at_copies_already_deleted_and_leaves_others()
    {
        Opened(Path.Combine(_temp, "gone (viewed).xmcd"));
        var workedIn = Opened(Path.Combine(_temp, "gone (edited).xmcd"), VersionKind.AutoSnapshot);

        Clean();

        Assert.Equal([workedIn.Key], _store.ListTracked().Select(t => t.Key));
    }

    [Fact]
    public void Read_only_copies_are_deleted_too()
    {
        var path = Copy("locked.xmcd", daysOld: 10);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Assert.Equal(1, Clean());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Missing_folder_is_nothing_to_do()
    {
        Assert.Equal(0, TempCopies.Clean(Path.Combine(_root, "none"), _store, [], Now, TimeSpan.FromDays(7)));
    }

    [Fact]
    public void Copies_go_to_the_given_folder()
    {
        var f = _store.Track(Path.Combine(_root, "work", "lab1.xmcd"));
        var bytes = Fixtures.Bytes(Fixtures.Worksheet());
        var e = _store.Add(f, bytes, VersionKind.UserSave, _validator.ValidateBytes(bytes, ".xmcd"))!;

        var copy = new RestoreService(_store, _validator, _temp).MakeTempCopy(f, e);

        Assert.Equal(_temp, Path.GetDirectoryName(copy));
    }
}
