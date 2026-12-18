using System.Xml.Linq;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class LiveExtractTests
{
    private static readonly XNamespace Ws = "http://schemas.mathsoft.com/worksheet30";
    private static readonly string NormalTemplate = Path.Combine(Path.GetDirectoryName(Fixtures.MathcadSchemaDir)!, "template", "EN", "Normal.xmct");

    // Expressions exactly as Mathcad 15's IMathInterface.XML returned them in live testing.
    private const string BadDefine =
        "<ml:define xmlns:ml=\"http://schemas.mathsoft.com/math30\"><ml:id xml:space=\"preserve\">bad</ml:id>" +
        "<ml:apply><ml:plus/><ml:id xml:space=\"preserve\">nope</ml:id><ml:real>1</ml:real></ml:apply></ml:define>";
    private const string SavedDefine =
        "<ml:define xmlns:ml=\"http://schemas.mathsoft.com/math30\"><ml:id xml:space=\"preserve\">saved</ml:id><ml:real>2</ml:real></ml:define>";
    private const string HelloId = "<ml:id xml:space=\"preserve\" xmlns:ml=\"http://schemas.mathsoft.com/math30\">hello</ml:id>";

    private static string Template() => File.ReadAllText(NormalTemplate);

    /// <summary>The blank template with the given region XML inserted, plus a binaryContent section.</summary>
    private static string BaseWith(string regionsXml, string binaryItems = "")
    {
        var text = Template().Replace("<regions></regions>", $"<regions>\r\n{regionsXml}\r\n\t</regions>");
        if (binaryItems.Length > 0) text = text.Replace("</worksheet>", $"\t<binaryContent>{binaryItems}</binaryContent>\r\n</worksheet>");
        return WorksheetDigest.Stamp(text);
    }

    private static string MathRegion(int id, double left, double top, string expr, int? renderingId = null) =>
        $"\t\t<region region-id=\"{id}\" left=\"{left}\" top=\"{top}\" width=\"44.25\" height=\"12.75\" align-x=\"{left + 20}\" align-y=\"{top + 9}\" " +
        "show-border=\"false\" show-highlight=\"false\" is-protected=\"true\" z-order=\"0\" background-color=\"inherit\" tag=\"\">" +
        $"<math error=\"stale\" optimize=\"false\" disable-calc=\"false\">{expr}</math>" +
        (renderingId is { } r ? $"<rendering item-idref=\"{r}\"/>" : "") + "</region>";

    private static ValidationResult Validate(string text) =>
        new WorksheetValidator(Fixtures.MathcadSchemaDir).ValidateBytes(Fixtures.Bytes(text), ".xmcd");

    [Fact]
    public void FromBlankTemplate_ProducesValidWorksheetWithLiveEquations()
    {
        var live = new[] { new LiveMathRegion(128, 1044, BadDefine), new LiveMathRegion(96, 140, HelloId) };

        var result = LiveExtract.Build(Template(), live);

        Assert.Equal(ValidationStatus.Valid, Validate(result.Text).Status);
        Assert.Equal((2, 0, 2), (result.Equations, result.Reused, result.Added));
        var regions = XDocument.Parse(result.Text).Root!.Element(Ws + "regions")!.Elements(Ws + "region").ToList();
        Assert.Equal(["72", "96"], regions.Select(r => r.Attribute("left")!.Value)); // pixels × 0.75, ordered top to bottom
        Assert.Equal(["105", "783"], regions.Select(r => r.Attribute("top")!.Value));
        Assert.Contains("nope", regions[1].Value);
        Assert.Equal("792", regions[1].Attribute("align-y")!.Value); // Mathcad places math by its baseline
        Assert.Contains("\r\n", result.Text);
        Assert.DoesNotContain("\r\r", result.Text);
    }

    [Fact]
    public void ReplacesBaseEquations_KeepsSizeOfMatchingOnes_DropsTheirPictures()
    {
        var baseXml = BaseWith(
            MathRegion(9, 324, 717, SavedDefine, renderingId: 10) + "\r\n" + MathRegion(11, 96, 783, HelloId, renderingId: 11),
            "<item item-id=\"10\">AAAA</item><item item-id=\"11\">BBBB</item>");
        // Region 11's equation was edited in place; region 9 was deleted; a new one was added.
        var live = new[] { new LiveMathRegion(128, 1044, BadDefine), new LiveMathRegion(400, 200, SavedDefine) };

        var result = LiveExtract.Build(baseXml, live);

        Assert.Equal(ValidationStatus.Valid, Validate(result.Text).Status);
        Assert.Equal((2, 1, 1, 1), (result.Equations, result.Reused, result.Added, result.Removed));
        var root = XDocument.Parse(result.Text).Root!;
        var regions = root.Element(Ws + "regions")!.Elements(Ws + "region").ToList();
        var edited = regions.Single(r => r.Attribute("region-id")!.Value == "11");
        Assert.Equal("44.25", edited.Attribute("width")!.Value);
        Assert.Contains("nope", edited.Value);
        Assert.Null(edited.Element(Ws + "math")!.Attribute("error")); // stale error text is not carried over
        Assert.Null(edited.Element(Ws + "rendering"));                // stale picture of the old equation
        Assert.DoesNotContain(regions, r => r.Attribute("region-id")!.Value == "9");
        Assert.Equal("12", regions.Single(r => r.Attribute("left")!.Value == "300").Attribute("region-id")!.Value);
        Assert.Empty(root.Element(Ws + "binaryContent")!.Elements());
    }

    [Fact]
    public void KeepsNonMathRegionsAndTheirPictures()
    {
        var picture = "\t\t<region region-id=\"3\" left=\"10\" top=\"10\" width=\"50\" height=\"50\"><picture><png item-idref=\"5\"/></picture></region>";
        var baseXml = BaseWith(picture + "\r\n" + MathRegion(4, 96, 783, HelloId, renderingId: 6),
            "<item item-id=\"5\">CCCC</item><item item-id=\"6\">DDDD</item>");

        var result = LiveExtract.Build(baseXml, [new LiveMathRegion(128, 1044, HelloId)]);

        var root = XDocument.Parse(result.Text).Root!;
        Assert.Contains(root.Element(Ws + "regions")!.Elements(Ws + "region"), r => r.Attribute("region-id")!.Value == "3");
        Assert.Equal(["5"], root.Element(Ws + "binaryContent")!.Elements().Select(i => i.Attribute("item-id")!.Value));
    }

    [Fact]
    public void SameInputs_GiveIdenticalOutput()
    {
        var baseXml = BaseWith(MathRegion(4, 96, 783, HelloId, renderingId: 6), "<item item-id=\"6\">DDDD</item>");
        var live = new[] { new LiveMathRegion(128, 1044, BadDefine), new LiveMathRegion(40, 40, HelloId) };
        Assert.Equal(LiveExtract.Build(baseXml, live).Text, LiveExtract.Build(baseXml, live).Text);
    }

    [Fact]
    public void UnreadableLiveEquation_IsSkippedAndReported()
    {
        var result = LiveExtract.Build(Template(), [new LiveMathRegion(10, 10, "<ml:id>unclosed"), new LiveMathRegion(20, 20, HelloId)]);

        Assert.Equal(1, result.Equations);
        Assert.Single(result.Skipped);
        Assert.Equal(ValidationStatus.Valid, Validate(result.Text).Status);
    }

    [Fact]
    public void RejectsBaseThatIsNotAWorksheet()
    {
        Assert.Throws<InvalidDataException>(() => LiveExtract.Build("<?xml version=\"1.0\"?><other/>", []));
    }
}
