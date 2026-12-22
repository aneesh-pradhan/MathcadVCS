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
        Assert.Contains("$(\"given\")", page);
    }

    [Theory]
    [InlineData("a.xmcd", true)]
    [InlineData("a.XMCDZ", true)]
    [InlineData("a.mcd", false)]
    public void Only_xml_worksheets_can_be_shown(string name, bool can) => Assert.Equal(can, WebReader.CanShow(name));
}
