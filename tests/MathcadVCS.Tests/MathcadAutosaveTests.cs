using MathcadVCS.Core;

namespace MathcadVCS.Tests;

/// <summary>Files from Mathcad's autosave folder join the history of the sheet they were made from.</summary>
public class MathcadAutosaveTests : IDisposable
{
    private const string DocA = "171D7FE6-482A-4014-AB7A-9CAA0C461CD2";
    private const string DocB = "2E6A1C55-0B3D-4F6B-9A61-5D0C3F7E8B21";
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 19, 55, 0, TimeSpan.FromHours(-8));

    private readonly string _root = Fixtures.TempDir();
    private readonly string _work = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);

    public void Dispose()
    {
        foreach (var d in new[] { _root, _work })
            try { Directory.Delete(d, true); } catch (IOException) { }
    }

    private string AutosaveOf(string path) =>
        Path.Combine(_work, "Autosave", path.Replace("#", "##").Replace(".", "#D").Replace(":", "#C").Replace("\\", "#S") + ".xmcd");

    private void Add(HistoryStore s, TrackedFile f, string text, VersionKind kind, DateTimeOffset at) =>
        s.Add(f, Fixtures.Bytes(text), kind, _validator.ValidateBytes(Fixtures.Bytes(text), ".xmcd"), time: at);

    private VersionEntry? AddAutosave(HistoryStore s, TrackedFile f, string text, DateTimeOffset at) =>
        s.AddAutosave(f, Fixtures.Bytes(text), _validator.ValidateBytes(Fixtures.Bytes(text), ".xmcd"), at, ".xmcd");

    [Fact]
    public void Names_are_decoded()
    {
        // As Mathcad 15 wrote it.
        Assert.Equal(@"C:\Users\me\Temp\sheets\plotlive.xmcd", MathcadAutosave.SourcePath("C#C#SUsers#Sme#STemp#Ssheets#Splotlive#Dxmcd.xmcd"));
        Assert.Equal(@"\\server\hw\a b.xmcd", MathcadAutosave.SourcePath("#S#Sserver#Shw#Sa b#Dxmcd.xmcd"));
        Assert.Equal(@"C:\Temp\hw #3 v1.2 (a&b)_x+y.xmcd", MathcadAutosave.SourcePath("C#C#STemp#Shw ##3 v1#D2 (a&b)_x+y#Dxmcd.xmcd"));
        Assert.Equal(@"C:\C#Code\a.xmcd", MathcadAutosave.SourcePath("C#C#SC##Code#Sa#Dxmcd.xmcd")); // not "C" + ":" + "ode"
        Assert.Null(MathcadAutosave.SourcePath("C#C#Shw#Qodd#Dxmcd.xmcd")); // an escape not seen before
        Assert.Null(MathcadAutosave.SourcePath("hw#S3.xmcd"));
        Assert.Null(MathcadAutosave.SourcePath("document2.xmcd"));
        Assert.Equal("Untitled:2", MathcadAutosave.UntitledName(@"C:\x\Autosave\document2.xmcd"));
        Assert.Null(MathcadAutosave.UntitledName("documents.xmcd"));
    }

    [Fact]
    public void An_autosave_joins_the_sheet_named_in_its_file_name()
    {
        var s = new HistoryStore(_root);
        var sheet = Path.Combine(_work, "hw3.xmcd");
        File.WriteAllBytes(sheet, Fixtures.Bytes(Fixtures.Worksheet("a", documentId: DocA)));
        var file = s.TrackOpened(sheet).File;
        Add(s, file, Fixtures.Worksheet("a", documentId: DocA), VersionKind.Baseline, T0);
        var text = Fixtures.Worksheet("b", documentId: DocB);

        var joined = s.TrackAutosave(AutosaveOf(sheet), Fixtures.Bytes(text), T0.AddMinutes(1), []);
        Assert.Equal(file.Key, joined.Key);
        var entry = AddAutosave(s, joined, text, T0.AddMinutes(1));
        Assert.Equal(T0.AddMinutes(1), entry!.Time);
        Assert.Equal(entry.Id, s.LatestGood(file)!.Id);
        Assert.Single(s.ListTracked());

        // Renamed afterwards: the leftover file still finds it.
        var renamed = Path.Combine(_work, "hw3 final.xmcd");
        File.Move(sheet, renamed);
        var moved = s.TrackOpened(renamed).File;
        Assert.Equal(moved.Key, s.TrackAutosave(AutosaveOf(sheet), Fixtures.Bytes(text), T0.AddMinutes(1), []).Key);
    }

    [Fact]
    public void The_file_of_a_sheet_found_with_unsaved_changes_does_not_pass_for_the_newest_version()
    {
        var s = new HistoryStore(_root);
        var file = s.Track(Path.Combine(_work, "hw3.xmcd"));
        var saved = Fixtures.Bytes(Fixtures.Worksheet("saved", documentId: DocA));
        var valid = _validator.ValidateBytes(saved, ".xmcd");
        AddAutosave(s, file, Fixtures.Worksheet("edited", documentId: DocA), T0.AddMinutes(5));
        var newest = s.LatestGood(file)!.Id;

        var baseline = s.AddBaseline(file, saved, valid, written: T0, unsavedChanges: true);
        Assert.Equal(T0, baseline!.Time);
        Assert.Equal(newest, s.LatestGood(file)!.Id);

        // Found again after a restart: the file is already held.
        Assert.Null(s.AddBaseline(file, saved, valid, written: T0, unsavedChanges: true));

        // Without unsaved changes the file is what is on screen, so it is the newest version.
        var reopened = s.AddBaseline(file, saved, valid, written: T0, unsavedChanges: false);
        Assert.Equal(reopened!.Id, s.LatestGood(file)!.Id);
    }

    [Fact]
    public void An_autosave_seen_before_its_sheet_does_not_stop_the_sheet_from_being_followed()
    {
        var s = new HistoryStore(_root);
        var old = Path.Combine(_work, "hw3.xmcd");
        File.WriteAllBytes(old, Fixtures.Bytes(Fixtures.Worksheet("a", documentId: DocA)));
        Add(s, s.TrackOpened(old).File, Fixtures.Worksheet("a", documentId: DocA), VersionKind.Baseline, T0);
        var renamed = Path.Combine(_work, "renamed.xmcd");
        File.Move(old, renamed);

        var joined = s.TrackAutosave(AutosaveOf(renamed), Fixtures.Bytes(Fixtures.Worksheet("b", documentId: DocA)), T0.AddMinutes(1), []);
        Assert.Equal([old], joined.PreviousPaths);
        Assert.Single(s.ListVersions(joined));
    }

    [Fact]
    public void An_unsaved_sheets_autosave_joins_it_by_id_or_number()
    {
        var s = new HistoryStore(_root);
        var path = Path.Combine(_work, "Autosave", "document2.xmcd");
        var bytes = Fixtures.Bytes(Fixtures.Worksheet("q", documentId: DocA));
        var untitled = s.TrackUntitled("Untitled:2", T0);

        Assert.Equal(untitled.Key, s.TrackAutosave(path, bytes, T0.AddMinutes(1), [(untitled, T0)]).Key);
        // Written before this Untitled:2 was opened, so it is another sheet's.
        Assert.NotEqual(untitled.Key, s.TrackAutosave(path, bytes, T0.AddMinutes(-1), [(untitled, T0)]).Key);
        // After a restart the sheet isn't open, but a snapshot recorded its ID.
        Add(s, untitled, Fixtures.Worksheet("p", documentId: DocA), VersionKind.AutoSnapshot, T0);
        Assert.Equal(untitled.Key, s.TrackAutosave(path, bytes, T0.AddMinutes(1), []).Key);
    }

    [Fact]
    public void An_autosave_of_an_unknown_sheet_is_kept_too()
    {
        var s = new HistoryStore(_root);
        var path = Path.Combine(_work, "Autosave", "document7.xmcd");
        Assert.Equal(path, s.TrackAutosave(path, Fixtures.Bytes(Fixtures.Worksheet()), T0, []).SourcePath);
        // The sheet itself is gone: its history is kept under its real path.
        var gone = Path.Combine(_work, "gone.xmcd");
        Assert.Equal(gone, s.TrackAutosave(AutosaveOf(gone), Fixtures.Bytes(Fixtures.Worksheet()), T0, []).SourcePath);
    }

    [Fact]
    public void An_autosave_of_a_state_already_held_is_skipped()
    {
        const string Head = "<worksheet version=\"3.0.3\" xmlns=\"http://schemas.mathsoft.com/worksheet30\">";
        // The autosave leaves out region pictures, so its items are numbered differently.
        string Snapshot(string image) => $"{Head}<regions><region><math/><rendering item-idref=\"1\"/></region><region><picture><png item-idref=\"2\"/></picture></region></regions>" +
            $"<binaryContent><item item-id=\"1\">AAAA</item><item item-id=\"2\">{image}</item></binaryContent></worksheet>";
        string Autosave(string image) => $"{Head}<regions><region><math/></region><region><picture><png item-idref=\"1\"/></picture></region></regions>" +
            $"<binaryContent><item item-id=\"1\">{image}</item></binaryContent></worksheet>";
        var s = new HistoryStore(_root);
        var file = s.Track(Path.Combine(_work, "a.xmcd"));
        Add(s, file, Snapshot("BBBB"), VersionKind.AutoSnapshot, T0);

        Assert.Null(AddAutosave(s, file, Autosave("BBBB"), T0.AddMinutes(1)));
        Assert.NotNull(AddAutosave(s, file, Autosave("CCCC"), T0.AddMinutes(2)));
        Assert.Null(AddAutosave(s, file, Autosave("CCCC"), T0.AddMinutes(2))); // the same file, seen again after a restart
        Assert.Equal(2, s.ListVersions(file).Count);
        Assert.False(AddAutosave(s, file, "not xml at all", T0.AddMinutes(3))!.IsGood); // kept, but marked corrupt
    }
}
