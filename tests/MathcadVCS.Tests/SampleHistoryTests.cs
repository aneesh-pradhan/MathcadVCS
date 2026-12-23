using System.Xml.Linq;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class SampleHistoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private readonly string _root = Fixtures.TempDir();
    private readonly HistoryStore _store;
    private readonly WorksheetValidator _validator = new(null);

    public SampleHistoryTests() => _store = new HistoryStore(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void Has_versions_that_can_all_be_read_and_compared()
    {
        var file = SampleHistory.Add(_store, _validator, Now);
        var versions = _store.ListVersions(file);

        Assert.Equal([VersionKind.UserSave, VersionKind.LiveExtract, VersionKind.UserSave, VersionKind.AutoSnapshot, VersionKind.Baseline], versions.Select(v => v.Kind));
        Assert.All(versions, v => Assert.True(v.Status == ValidationStatus.Valid && v.Time < Now && WebReader.CanShow(v.FileName)));
        Assert.Equal(("Submitted", true), (versions[0].Label, versions[0].Pinned));
        Assert.Single(versions[1].RegionErrors);

        var comparer = new VersionComparer(_store);
        foreach (var (newer, older) in versions.Zip(versions.Skip(1)))
            Assert.NotEmpty(comparer.Compare(file, older, newer).Diff!.Items);
        var fix = Assert.Single(comparer.Compare(file, versions[1], versions[0]).Diff!.Items);
        Assert.Equal(ChangeKind.Changed, fix.Kind);
    }

    [MathcadFact]
    public void Every_version_follows_Mathcads_schema()
    {
        var validator = new WorksheetValidator(Fixtures.MathcadSchemaDir);
        Assert.True(validator.HasSchema, validator.SchemaError);
        var file = SampleHistory.Add(_store, validator, Now);
        Assert.All(_store.ListVersions(file), v => Assert.True(v.Status == ValidationStatus.Valid, $"{v.Kind}: {string.Join("; ", v.Messages)}"));
    }

    [Fact]
    public void Refers_only_to_plots_and_pictures_it_holds()
    {
        XNamespace ws = "http://schemas.mathsoft.com/worksheet30";
        var sheet = XDocument.Parse(WebReader.SampleSheet());
        var items = sheet.Descendants(ws + "item").Select(i => (string)i.Attribute("item-id")!).ToHashSet();
        Assert.All(sheet.Descendants().Attributes("item-idref"), a => Assert.Contains(a.Value, items));
    }

    [Fact]
    public void Text_styles_name_a_character_set() // the schema calls it optional, but Mathcad refuses a sheet without it
    {
        XNamespace ws = "http://schemas.mathsoft.com/worksheet30";
        var styles = XDocument.Parse(WebReader.SampleSheet()).Descendants(ws + "textStyle").Elements(ws + "inlineAttr").ToList();
        Assert.NotEmpty(styles);
        Assert.All(styles, s => Assert.NotNull(s.Attribute("font-charset")));
    }

    [Fact]
    public void Has_a_plot_that_can_be_read()
    {
        var plot = Assert.Single(WorksheetDiff.ReadRegions(WebReader.SampleSheet()), r => r.Kind == "plot");
        Assert.NotNull(plot.Graphic!.Plot?.Axes);
    }

    [Fact]
    public void Is_added_once_and_can_be_removed()
    {
        var file = SampleHistory.Add(_store, _validator, Now);
        SampleHistory.Add(_store, _validator, Now.AddDays(1));
        Assert.Equal(5, _store.ListVersions(file).Count);
        Assert.True(SampleHistory.IsSample(Assert.Single(_store.ListTracked())));
        Assert.True(RestoreService.IsUntitled(file.SourcePath)); // there is no original to restore

        _store.Forget(file);
        Assert.Empty(_store.ListTracked());
    }

    [Fact]
    public void Files_outside_the_history_can_be_shown_and_compared()
    {
        var restore = new RestoreService(_store, _validator, Path.Combine(_root, "temp"));
        string Sheet(string folder, string text)
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName, "hw #1.xmcd");
            File.WriteAllBytes(path, Fixtures.Bytes(Fixtures.Worksheet(text)));
            return path;
        }
        var (a, b) = (Sheet("mine", "first"), Sheet("theirs", "second"));

        Assert.Contains("data-name=\"hw #1.xmcd\"", File.ReadAllText(restore.MakeTempPage(a)));
        var page = File.ReadAllText(restore.MakeTempComparison(a, b));
        Assert.Contains(a, page); // same file name, so the whole path tells them apart
        Assert.Contains(b, page);

        File.WriteAllText(b, "not a worksheet");
        Assert.Throws<InvalidDataException>(() => restore.MakeTempComparison(a, b));
    }
}
