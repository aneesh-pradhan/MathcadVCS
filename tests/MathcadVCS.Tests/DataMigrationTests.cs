using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class DataMigrationTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);
    private string Old => Path.Combine(_root, "old");
    private string New => Path.Combine(_root, "new");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static Dictionary<string, string> Contents(string dir) => Directory
        .EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(dir, f), f => Convert.ToHexString(File.ReadAllBytes(f)));

    [Fact]
    public void Moves_history_with_labels_and_leaves_the_old_folder_as_it_was()
    {
        var store = new HistoryStore(Path.Combine(Old, "history"));
        var file = store.Track(@"C:\hw\hw3.xmcd");
        var bytes = Fixtures.Bytes(Fixtures.Worksheet("a"));
        var version = store.Add(file, bytes, VersionKind.UserSave, _validator.ValidateBytes(bytes, ".xmcd"))!;
        store.Annotate(file, version.Id, "Submitted", pinned: true);
        Write(@"old\settings.json", """{ "PollSeconds": 7 }""");
        var before = Contents(Old);

        var result = DataMigration.Run(Old, New);

        Assert.True(result!.Succeeded);
        Assert.Equal(before.Count, result.Files);
        Assert.Equal(before, Contents(Old));
        Assert.Equal(before, Contents(New));
        Assert.False(Directory.Exists(New + ".partial"));
        var moved = new HistoryStore(Path.Combine(New, "history"));
        var entry = Assert.Single(moved.ListVersions(Assert.Single(moved.ListTracked())));
        Assert.Equal(("Submitted", true), (entry.Label, entry.Pinned));
        Assert.Equal(bytes, moved.ReadVersion(moved.ListTracked()[0], entry));
    }

    [Fact]
    public void Runs_once_and_never_overwrites_a_new_folder_in_use()
    {
        Write(@"old\log.txt", "old");
        Assert.NotNull(DataMigration.Run(Old, New));
        Write(@"new\log.txt", "newer");

        Assert.Null(DataMigration.Run(Old, New));
        Assert.Equal("newer", File.ReadAllText(Path.Combine(New, "log.txt")));
        Assert.Equal(New, DataMigration.Choose(Old, New));
    }

    [Fact]
    public void Without_old_data_the_new_folder_is_used()
    {
        Assert.Null(DataMigration.Run(Old, New));
        Assert.Equal(New, DataMigration.Choose(Old, New));
        Assert.False(Directory.Exists(New));
    }

    [Fact]
    public void An_empty_new_folder_and_an_interrupted_attempt_are_replaced()
    {
        Write(@"old\log.txt", "old");
        Directory.CreateDirectory(New);
        Write(@"new.partial\half.xmcd", "torn");
        Assert.Equal(Old, DataMigration.Choose(Old, New));

        Assert.True(DataMigration.Run(Old, New)!.Succeeded);
        Assert.Equal(["log.txt"], Contents(New).Keys);
    }

    [Fact]
    public void A_file_that_cannot_be_read_keeps_the_old_folder_in_use()
    {
        Write(@"old\a.txt", "a");
        Write(@"old\b.txt", "b");
        using (File.Open(Path.Combine(Old, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = DataMigration.Run(Old, New)!;
            Assert.False(result.Succeeded);
            Assert.Equal(Old, DataMigration.Choose(Old, New));
            Assert.False(Directory.Exists(New) || Directory.Exists(New + ".partial"));
        }
        Assert.True(DataMigration.Run(Old, New)!.Succeeded); // works at the next start
    }

    [Fact]
    public void Unfinished_snapshots_are_left_behind()
    {
        Write(@"old\history\_staging\x.xmcd", "x");
        Write(@"old\log.txt", "old");
        Assert.Equal(1, DataMigration.Run(Old, New)!.Files);
        Assert.Equal(["log.txt"], Contents(New).Keys);
    }

    [Theory]
    [InlineData("old", @"\my history", "new")]
    [InlineData("elsewhere", "", "elsewhere")]
    [InlineData("old-but-other", "", "old-but-other")]
    public void A_chosen_history_folder_moves_only_if_it_was_inside_the_old_one(string folder, string rest, string expected)
    {
        new AppSettings { HistoryDir = Path.Combine(_root, folder) + rest }.Save(Path.Combine(Old, "settings.json"));
        Assert.True(DataMigration.Run(Old, New)!.Succeeded);
        Assert.Equal(Path.Combine(_root, expected) + rest, AppSettings.Load(Path.Combine(New, "settings.json")).HistoryDir);
    }
}
