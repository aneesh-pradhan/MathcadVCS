using System.Net;
using System.Text.RegularExpressions;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

/// <summary>A stored version is shown in the browser reader by putting it in the page.</summary>
public class WebReaderTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly string _temp = Fixtures.TempDir();

    public void Dispose()
    {
        foreach (var d in new[] { _root, _temp })
            try { Directory.Delete(d, true); } catch (IOException) { }
    }

    [Fact]
    public void The_page_holds_the_version_and_its_name()
    {
        var store = new HistoryStore(_root);
        var validator = new WorksheetValidator(null);
        var file = store.Track(@"C:\hw\hw #3.xmcd");
        var bytes = Fixtures.Bytes(Fixtures.Worksheet("a </script> b"));
        var version = store.Add(file, bytes, VersionKind.UserSave, validator.ValidateBytes(bytes, ".xmcd"))!;
        const string name = "hw #3.xmcd · \"final\" <b>&";

        var path = new RestoreService(store, validator, _temp).MakeTempPage(file, version, name);

        Assert.Equal(_temp, Path.GetDirectoryName(path));
        Assert.EndsWith(".html", path);
        var page = File.ReadAllText(path);
        var given = Assert.Single(Regex.Matches(page, "<script type=\"text/plain\" id=\"given\" data-name=\"([^\"]*)\">([^<]*)</script>"));
        Assert.Equal(name, WebUtility.HtmlDecode(given.Groups[1].Value));
        Assert.Equal(bytes, Convert.FromBase64String(given.Groups[2].Value));
        Assert.Contains("default-src 'none'", page); // the page still can't send the sheet anywhere
        Assert.Contains("[\"given\", \"older\", \"newer\"]", page); // and it looks for the sheets by these ids
    }

    [Fact]
    public void A_comparison_holds_both_versions_and_numbers_the_changed_regions()
    {
        // The second region holds another one, which counts too: the page numbers every <region> in document order.
        static string Sheet(string x, string last) => "<worksheet xmlns=\"http://schemas.mathsoft.com/worksheet30\"><regions>" +
            "<region region-id=\"9\" left=\"6\" top=\"10\"><text><p>same</p></text></region>" +
            $"<region left=\"6\" top=\"100\"><area>{Math(x, 110)}</area></region>" + last + "</regions></worksheet>";
        static string Math(string value, int top) => $"<region left=\"6\" top=\"{top}\"><math><ml:define xmlns:ml=\"http://schemas.mathsoft.com/math30\">" +
            $"<ml:id>x</ml:id><ml:real>{value}</ml:real></ml:define></math></region>";
        var older = new ReaderSheet(Fixtures.Bytes(Sheet("1", "")), ".xmcd", "before");
        var newer = new ReaderSheet(Fixtures.Bytes(Sheet("2", "<region left=\"6\" top=\"300\"><text><p>a &lt;/script&gt; b</p></text></region>")), ".xmcd", "after");

        var page = WebReader.ComparePage(older, newer);

        Assert.Contains($"id=\"older\" data-name=\"before\">{Convert.ToBase64String(older.Bytes)}<", page);
        Assert.Contains($"id=\"newer\" data-name=\"after\">{Convert.ToBase64String(newer.Bytes)}<", page);
        var json = System.Text.Json.JsonDocument.Parse(Regex.Match(page, "id=\"changes\">([^<]*)</script>").Groups[1].Value).RootElement;
        Assert.Equal("1 changed, 1 added", json.GetProperty("summary").GetString());
        Assert.Equal("[[0,0]]", json.GetProperty("same").GetRawText());
        var (changed, added) = (json.GetProperty("changes")[0], json.GetProperty("changes")[1]);
        Assert.Equal((2, 2), (changed.GetProperty("before").GetProperty("index").GetInt32(), changed.GetProperty("after").GetProperty("index").GetInt32()));
        Assert.Equal("x := 2", changed.GetProperty("after").GetProperty("text").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, added.GetProperty("before").ValueKind);
        Assert.Equal(3, added.GetProperty("after").GetProperty("index").GetInt32());
        Assert.Equal("a </script> b", added.GetProperty("after").GetProperty("text").GetString());
    }

    [Fact]
    public void An_unreadable_version_is_named_instead_of_compared()
    {
        var good = new ReaderSheet(Fixtures.Bytes(Fixtures.Worksheet("a")), ".xmcd", "good");
        var cut = new ReaderSheet(Fixtures.Bytes("<worksheet><regions>"), ".xmcd", "the cut one");
        Assert.Contains("the cut one", Assert.Throws<InvalidDataException>(() => WebReader.ComparePage(good, cut)).Message);
    }

    [Theory]
    [InlineData("a.xmcd", true)]
    [InlineData("a.XMCDZ", true)]
    [InlineData("a.mcd", false)]
    public void Only_xml_worksheets_can_be_shown(string name, bool can) => Assert.Equal(can, WebReader.CanShow(name));
}
