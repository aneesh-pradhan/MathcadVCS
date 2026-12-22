using MathcadVCS.Core;

namespace MathcadVCS.Tests;

/// <summary>History follows a sheet that is renamed or moved, but not one that was copied.</summary>
public class RenameTests : IDisposable
{
    private const string DocA = "171D7FE6-482A-4014-AB7A-9CAA0C461CD2";
    private const string DocB = "2E6A1C55-0B3D-4F6B-9A61-5D0C3F7E8B21";
    private const string NoId = "00000000-0000-0000-0000-000000000000";

    private readonly string _root = Fixtures.TempDir();
    private readonly string _work = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);

    public void Dispose()
    {
        foreach (var d in new[] { _root, _work })
            try { Directory.Delete(d, true); } catch (IOException) { }
    }

    private string Sheet(string relative, string text)
    {
        var path = Path.Combine(_work, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Fixtures.Bytes(text));
        return path;
    }

    /// <summary>Opens a sheet and stores the file as it is on disk, like the app's baseline.</summary>
    private TrackedFile Open(HistoryStore s, string path, IEnumerable<string>? inUse = null)
    {
        var (file, _) = s.TrackOpened(path, inUse);
        var bytes = File.ReadAllBytes(path);
        s.Add(file, bytes, VersionKind.Baseline, _validator.ValidateBytes(bytes, ".xmcd"));
        return file;
    }

    [Fact]
    public void Renamed_sheet_keeps_its_history()
    {
        var s = new HistoryStore(_root);
        var old = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        var before = Open(s, old);
        // Mathcad gives the copies it writes for snapshots a fresh document ID; the sheet's own is in the file.
        Add(s, before, Fixtures.Worksheet("b", documentId: DocB), DateTimeOffset.Now.AddSeconds(5));

        var renamed = Path.Combine(_work, "hw3 final.xmcd");
        File.Move(old, renamed);
        var (after, movedFrom) = s.TrackOpened(renamed);

        Assert.Equal(old, movedFrom);
        Assert.Equal(renamed, after.SourcePath);
        Assert.Equal(HistoryStore.KeyFor(renamed), after.Key);
        Assert.Equal([old], after.PreviousPaths);
        Assert.Equal(2, s.ListVersions(after).Count);
        var only = Assert.Single(s.ListTracked());
        Assert.Equal(renamed, only.SourcePath);
        Assert.Equal([old], only.PreviousPaths);
    }

    [Fact]
    public void Moved_twice_remembers_every_earlier_path()
    {
        var s = new HistoryStore(_root);
        var first = Sheet(@"School\hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        Open(s, first);
        var second = Path.Combine(_work, "Archive", "hw3.xmcd");
        Directory.CreateDirectory(Path.GetDirectoryName(second)!);
        File.Move(first, second);
        s.TrackOpened(second);
        var third = Path.Combine(_work, "hw3 v2.xmcd");
        File.Move(second, third);

        var (file, movedFrom) = s.TrackOpened(third);

        Assert.Equal(second, movedFrom);
        Assert.Equal([first, second], file.PreviousPaths);
        Assert.Single(s.ListVersions(file));
    }

    [Fact]
    public void Copy_gets_its_own_history_that_says_where_it_came_from()
    {
        var s = new HistoryStore(_root);
        var hw3 = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        var original = Open(s, hw3);
        var hw4 = Path.Combine(_work, "hw4.xmcd");
        File.Copy(hw3, hw4);

        var (copy, movedFrom) = s.TrackOpened(hw4);

        Assert.Null(movedFrom);
        Assert.NotEqual(original.Key, copy.Key);
        Assert.Equal(hw3, copy.CopiedFrom);
        Assert.Empty(s.ListVersions(copy));
        Assert.Single(s.ListVersions(original));
        Assert.Equal(2, s.ListTracked().Count);
    }

    [Fact]
    public void Copy_knows_its_original_while_that_is_open()
    {
        var s = new HistoryStore(_root);
        var hw3 = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        Open(s, hw3);
        var hw4 = Path.Combine(_work, "hw4.xmcd");
        File.Copy(hw3, hw4);

        Assert.Equal(hw3, s.TrackOpened(hw4, inUse: [hw3]).File.CopiedFrom);
    }

    [Fact]
    public void Of_several_sheets_with_one_id_the_original_is_the_one_with_the_same_content()
    {
        var s = new HistoryStore(_root);
        var hw3 = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        Open(s, hw3);
        Open(s, Sheet("hw4.xmcd", Fixtures.Worksheet("b", documentId: DocA))); // seen later, but its content differs
        var copy = Sheet("hw3 copy.xmcd", Fixtures.Worksheet("a", documentId: DocA));

        Assert.Equal(hw3, s.TrackOpened(copy).File.CopiedFrom);
    }

    [Fact]
    public void Same_document_with_different_content_is_not_taken_for_a_rename()
    {
        // hw3 was copied to start hw4, hw4 was edited, then hw3 was deleted: hw4 is still not hw3.
        var s = new HistoryStore(_root);
        var hw3 = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        var original = Open(s, hw3);
        File.Delete(hw3);
        var hw4 = Sheet("hw4.xmcd", Fixtures.Worksheet("edited", documentId: DocA));

        var (file, movedFrom) = s.TrackOpened(hw4);

        Assert.Null(movedFrom);
        Assert.NotEqual(original.Key, file.Key);
        Assert.Single(s.ListVersions(original));
    }

    [Fact]
    public void Same_content_of_another_document_is_not_taken_for_a_rename()
    {
        var s = new HistoryStore(_root);
        var a = Sheet("a.xmcd", Fixtures.Worksheet("x", documentId: DocA));
        Open(s, a);
        File.Delete(a);
        var b = Sheet("b.xmcd", Fixtures.Worksheet("x", documentId: DocB));

        Assert.Null(s.TrackOpened(b).MovedFrom);
        Assert.Equal(2, s.ListTracked().Count);
    }

    [Fact]
    public void Sheets_without_an_id_follow_only_on_identical_content()
    {
        var s = new HistoryStore(_root);
        var old = Sheet("old.xmcd", Fixtures.Worksheet("x", documentId: NoId));
        Open(s, old);
        File.Move(old, Path.Combine(_work, "new.xmcd"));
        Assert.Equal(old, s.TrackOpened(Path.Combine(_work, "new.xmcd")).MovedFrom);

        // An all-zero ID marks no document, so it doesn't make two different sheets copies of each other.
        var other = Sheet("other.xmcd", Fixtures.Worksheet("y", documentId: NoId));
        Assert.Null(s.TrackOpened(other).File.CopiedFrom);
    }

    [Fact]
    public void History_of_a_sheet_open_elsewhere_is_left_alone()
    {
        var s = new HistoryStore(_root);
        var old = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        Open(s, old);
        File.Move(old, Path.Combine(_work, "hw3b.xmcd"));

        Assert.Null(s.TrackOpened(Path.Combine(_work, "hw3b.xmcd"), inUse: [old.ToUpperInvariant()]).MovedFrom);
    }

    [Fact]
    public void Existing_history_under_the_path_wins()
    {
        var s = new HistoryStore(_root);
        var a = Sheet("a.xmcd", Fixtures.Worksheet("x", documentId: DocA));
        var aFile = Open(s, a);
        var b = Sheet("b.xmcd", Fixtures.Worksheet("y", documentId: DocB));
        var bFile = Open(s, b);
        File.Delete(a);
        File.WriteAllBytes(b, Fixtures.Bytes(Fixtures.Worksheet("x", documentId: DocA)));

        var (file, movedFrom) = s.TrackOpened(b);

        Assert.Null(movedFrom);
        Assert.Equal(bFile.Key, file.Key);
        Assert.Single(s.ListVersions(aFile));
    }

    [Fact]
    public void Empty_history_left_at_the_new_path_is_replaced()
    {
        // The old app tracked the renamed sheet under its new path before this existed, storing nothing yet.
        var s = new HistoryStore(_root);
        var old = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        Open(s, old);
        var renamed = Path.Combine(_work, "hw3b.xmcd");
        File.Move(old, renamed);
        s.Track(renamed);

        var (file, movedFrom) = s.TrackOpened(renamed);

        Assert.Equal(old, movedFrom);
        Assert.Single(s.ListVersions(file));
        Assert.Single(s.ListTracked());
    }

    [Fact]
    public void A_history_of_Mathcad_autosave_copies_is_not_a_sheet_to_follow()
    {
        var s = new HistoryStore(_root);
        var autosave = Sheet(@"Autosave\hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        var auto = s.Track(autosave);
        var bytes = File.ReadAllBytes(autosave);
        s.Add(auto, bytes, VersionKind.MathcadAutosave, _validator.ValidateBytes(bytes, ".xmcd"));
        File.Delete(autosave);
        var sheet = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));

        Assert.Null(s.TrackOpened(sheet).MovedFrom);
        Assert.Single(s.ListVersions(auto));
    }

    [Fact]
    public void A_sheet_is_recognized_by_an_id_it_had_before_a_snapshot_changed_it()
    {
        var s = new HistoryStore(_root);
        var hw3 = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        var file = Open(s, hw3);
        var hw4 = Path.Combine(_work, "hw4.xmcd");
        File.Copy(hw3, hw4);
        // A full-copy snapshot gives the open sheet a new ID, and the next save writes it to the file.
        Add(s, file, Fixtures.Worksheet("b", documentId: DocB), DateTimeOffset.Now.AddSeconds(5));
        Add(s, file, Fixtures.Worksheet("c", documentId: DocB), DateTimeOffset.Now.AddSeconds(6), VersionKind.UserSave);

        Assert.Equal(hw3, s.TrackOpened(hw4).File.CopiedFrom);

        // An earlier version was put back, then the sheet was renamed.
        File.Delete(hw3);
        var renamed = Sheet("hw3 final.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        Assert.Equal(hw3, s.TrackOpened(renamed).MovedFrom);
    }

    [Fact]
    public void Histories_from_before_ids_were_recorded_are_still_followed()
    {
        var s = new HistoryStore(_root);
        var old = Sheet("hw3.xmcd", Fixtures.Worksheet("a", documentId: DocA));
        var file = Open(s, old);
        var index = Path.Combine(file.Directory, "index.jsonl");
        File.WriteAllText(index, File.ReadAllText(index).Replace($"\"documentId\":\"{DocA}\"", "\"documentId\":null"));
        Assert.Null(s.ListVersions(file)[0].DocumentId);
        File.Move(old, Path.Combine(_work, "new.xmcd"));

        Assert.Equal(old, s.TrackOpened(Path.Combine(_work, "new.xmcd")).MovedFrom);
    }

    [Fact]
    public void Document_id_is_read_and_all_zero_counts_as_none()
    {
        Assert.Equal(DocA, HistoryStore.DocumentId(Fixtures.Bytes(Fixtures.Worksheet(documentId: DocA.ToLowerInvariant())), ".xmcd"));
        Assert.Null(HistoryStore.DocumentId(Fixtures.Bytes(Fixtures.Worksheet(documentId: NoId)), ".xmcd"));
        Assert.Null(HistoryStore.DocumentId(Fixtures.Bytes("not a worksheet"), ".xmcd"));
    }

    [Fact]
    public void Unsaved_sheets_with_the_same_name_get_separate_histories()
    {
        var s = new HistoryStore(_root);
        var t0 = DateTimeOffset.Now;
        var monday = s.TrackUntitled("Untitled:1", t0);
        var tuesday = s.TrackUntitled("Untitled:1", t0.AddDays(1));

        Assert.NotEqual(monday.Key, tuesday.Key);
        Assert.Equal("Untitled:1", monday.SourcePath);
        Assert.Equal("Untitled:1", tuesday.DisplayName);
        Assert.Equal(monday.Key, s.TrackUntitled("Untitled:1", t0).Key);
    }

    [Fact]
    public void An_unsaved_sheet_has_no_history_until_a_version_is_stored()
    {
        var s = new HistoryStore(_root);
        var t0 = DateTimeOffset.Now;
        var blank = s.TrackUntitled("Untitled:1", t0);
        Assert.Empty(s.ListTracked());
        Assert.Empty(s.ListVersions(blank));

        // Saved before any snapshot: there is nothing to move.
        Assert.Equal(0, s.MoveVersions(blank, s.Track(Path.Combine(_work, "lab1.xmcd"))));

        var used = s.TrackUntitled("Untitled:2", t0);
        Add(s, used, Fixtures.Worksheet("a"), t0);
        Assert.Single(s.ListVersions(Assert.Single(s.ListTracked(), f => f.SourcePath == "Untitled:2")));
    }

    [Fact]
    public void Empty_histories_of_unsaved_sheets_are_removed_and_others_kept()
    {
        var s = new HistoryStore(_root);
        var used = s.TrackUntitled("Untitled:1", DateTimeOffset.Now);
        Add(s, used, Fixtures.Worksheet("a"), DateTimeOffset.Now);
        var named = s.Track(Path.Combine(_work, "lab1.xmcd"));
        // As older builds left it: metadata and an empty versions folder.
        var left = Path.Combine(_root, "Untitled_1_639335079263194663_b9241cbda1");
        Directory.CreateDirectory(Path.Combine(left, "versions"));
        File.Copy(Path.Combine(used.Directory, "source.json"), Path.Combine(left, "source.json"));

        Assert.Equal(1, s.RemoveEmptyUntitled());

        Assert.False(Directory.Exists(left));
        Assert.Equal(new[] { named.Key, used.Key }.Order(), s.ListTracked().Select(f => f.Key).Order());
        Assert.Equal(0, s.RemoveEmptyUntitled());
    }

    [Fact]
    public void First_save_moves_untitled_snapshots_into_the_named_history()
    {
        var s = new HistoryStore(_root);
        var t0 = DateTimeOffset.Now;
        var untitled = s.TrackUntitled("Untitled:1", t0);
        Add(s, untitled, Fixtures.Worksheet("a"), t0.AddSeconds(1));
        Add(s, untitled, Fixtures.Worksheet("b"), t0.AddSeconds(2));
        var named = s.Track(Path.Combine(_work, "lab1.xmcd"));
        Add(s, named, Fixtures.Worksheet("c"), t0.AddSeconds(3), VersionKind.Baseline);

        Assert.Equal(2, s.MoveVersions(untitled, named));

        var versions = s.ListVersions(named);
        Assert.Equal(3, versions.Count);
        Assert.Equal(VersionKind.Baseline, versions[0].Kind);
        Assert.Equal(Fixtures.Worksheet("a"), System.Text.Encoding.UTF8.GetString(s.ReadVersion(named, versions[2])));
        Assert.False(Directory.Exists(untitled.Directory));
        Assert.Single(s.ListTracked());
    }

    private void Add(HistoryStore s, TrackedFile f, string text, DateTimeOffset at, VersionKind kind = VersionKind.AutoSnapshot)
    {
        var bytes = Fixtures.Bytes(text);
        s.Add(f, bytes, kind, _validator.ValidateBytes(bytes, ".xmcd"), time: at);
    }
}
