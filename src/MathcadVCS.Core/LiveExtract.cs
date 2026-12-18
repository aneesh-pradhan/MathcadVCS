using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MathcadVCS.Core;

/// <summary>
/// A math region as Mathcad's automation interface reports it for an open worksheet.
/// <paramref name="X"/> and <paramref name="Y"/> are the region's top-left corner in screen pixels (96 per inch);
/// <paramref name="Xml"/> is IMathInterface.XML, the region's expression (e.g. &lt;ml:define …&gt;).
/// </summary>
public sealed record LiveMathRegion(double X, double Y, string Xml);

public sealed record LiveExtractResult(string Text, int Equations, int Reused, int Added, int Removed, IReadOnlyList<string> Skipped);

/// <summary>
/// Builds a worksheet file without asking Mathcad to save: every math region of a base worksheet (the newest stored
/// version) is replaced by the math regions read live from the open sheet, and everything else (text, plots, images,
/// settings) is kept from the base.
///
/// Facts this relies on (from Mathcad 15 and its worksheet30.xsd):
///  - a math region is &lt;region left top width height …&gt;&lt;math&gt;EXPR&lt;/math&gt;…&lt;/region&gt;, where EXPR is exactly
///    what IMathInterface.XML returns;
///  - left/top are in points, and the automation X/Y are pixels at 96 DPI, so points = pixels × 0.75;
///  - &lt;rendering&gt; (a cached picture of the equation) is optional, and Mathcad redraws math itself.
/// </summary>
public static class LiveExtract
{
    public const double PointsPerPixel = 0.75;
    private static readonly XNamespace Ws = "http://schemas.mathsoft.com/worksheet30";

    public static LiveExtractResult Build(string baseXml, IReadOnlyList<LiveMathRegion> live)
    {
        var doc = XDocument.Parse(baseXml, LoadOptions.PreserveWhitespace);
        var root = doc.Root;
        if (root is null || root.Name != Ws + "worksheet")
            throw new InvalidDataException("The base file is not a Mathcad 14/15 XML worksheet.");

        var regions = root.Element(Ws + "regions");
        if (regions is null)
        {
            regions = new XElement(Ws + "regions");
            if (root.Element(Ws + "binaryContent") is { } bin) bin.AddBeforeSelf(regions);
            else root.Add(regions);
        }

        var allRegions = regions.Descendants(Ws + "region").ToList();
        var nextId = allRegions.Select(r => (long?)ParseLong(r.Attribute("region-id")?.Value)).Max() ?? 0;
        var oldMath = allRegions.Where(r => r.Element(Ws + "math") is not null).ToList();

        // Rendered pictures referenced only by the math regions we drop are dropped too.
        var droppedImages = oldMath.Select(r => r.Element(Ws + "rendering")?.Attribute("item-idref")?.Value)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var r in oldMath) RemoveWithIndent(r);

        var unused = new List<XElement>(oldMath);
        var skipped = new List<string>();
        int reused = 0, added = 0;
        var newElements = new List<XElement>();
        foreach (var region in live.OrderBy(r => r.Y).ThenBy(r => r.X))
        {
            XElement expr;
            try { expr = XElement.Parse(region.Xml); }
            catch (XmlException ex)
            {
                skipped.Add($"equation at ({region.X}, {region.Y}): {ex.Message}");
                continue;
            }

            var left = Math.Round(region.X * PointsPerPixel, 2);
            var top = Math.Round(region.Y * PointsPerPixel, 2);
            var old = unused.FirstOrDefault(o =>
                Math.Abs(ParseDouble(o.Attribute("left")?.Value) - left) < 0.5 &&
                Math.Abs(ParseDouble(o.Attribute("top")?.Value) - top) < 0.5);

            XElement el;
            if (old is not null)
            {
                // Same place as an equation in the base: keep its id, size and styling, swap in the live expression.
                unused.Remove(old);
                reused++;
                var oldMathEl = old.Element(Ws + "math")!;
                var math = new XElement(Ws + "math", oldMathEl.Attributes().Where(a => a.Name.LocalName != "error"), expr);
                el = new XElement(Ws + "region", old.Attributes(), math,
                    old.Elements().Where(e => e.Name.LocalName is "metadata" or "indexes"));
            }
            else
            {
                added++;
                el = new XElement(Ws + "region",
                    new XAttribute("region-id", ++nextId),
                    new XAttribute("left", Fmt(left)),
                    new XAttribute("top", Fmt(top)),
                    new XAttribute("width", Fmt(EstimateWidth(expr))),
                    new XAttribute("height", "12.75"),
                    // Mathcad places a math region vertically by its baseline (align-y), not by top: without it the
                    // region opened at y = -12. The +9 pt offset is what Mathcad writes for a one-line equation.
                    // Horizontal placement follows left when align-x is absent (verified), so align-x is left out.
                    new XAttribute("align-y", Fmt(top + 9)),
                    new XAttribute("show-border", "false"),
                    new XAttribute("show-highlight", "false"),
                    new XAttribute("is-protected", "true"),
                    new XAttribute("z-order", "0"),
                    new XAttribute("background-color", "inherit"),
                    new XAttribute("tag", ""),
                    new XElement(Ws + "math", new XAttribute("optimize", "false"), new XAttribute("disable-calc", "false"), expr));
            }
            newElements.Add(el);
        }

        var closingIndent = regions.LastNode is XText t && string.IsNullOrWhiteSpace(t.Value) ? t : null;
        foreach (var el in newElements)
        {
            if (closingIndent is not null) closingIndent.AddBeforeSelf(new XText("\n\t\t"), el);
            else regions.Add(new XText("\n\t\t"), el);
        }
        if (closingIndent is null && newElements.Count > 0) regions.Add(new XText("\n\t"));

        if (droppedImages.Count > 0 && root.Element(Ws + "binaryContent") is { } binary)
        {
            var stillUsed = root.Descendants().Attributes("item-idref").Select(a => a.Value).ToHashSet(StringComparer.Ordinal);
            foreach (var item in binary.Elements(Ws + "item").ToList())
            {
                var id = item.Attribute("item-id")?.Value;
                if (id is not null && droppedImages.Contains(id) && !stillUsed.Contains(id)) RemoveWithIndent(item);
            }
        }

        return new LiveExtractResult(Serialize(doc), newElements.Count, reused, added, unused.Count, skipped);
    }

    /// <summary>
    /// Writes the document the way Mathcad does: XML declaration, then the digest PI on its own line, CRLF line ends.
    /// </summary>
    private static string Serialize(XDocument doc)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n");
        foreach (var node in doc.Nodes())
        {
            if (node is XProcessingInstruction { Target: "validation-md5-digest" }) continue;
            sb.Append(node.ToString(SaveOptions.DisableFormatting)).Append('\n');
        }
        var text = sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
        return WorksheetDigest.Stamp(text);
    }

    private static void RemoveWithIndent(XElement el)
    {
        if (el.PreviousNode is XText t && string.IsNullOrWhiteSpace(t.Value)) t.Remove();
        el.Remove();
    }

    /// <summary>Rough width for an equation Mathcad has never laid out; Mathcad recomputes it when the sheet opens.</summary>
    private static double EstimateWidth(XElement expr)
    {
        var chars = expr.DescendantNodesAndSelf().OfType<XText>().Sum(t => t.Value.Trim().Length);
        var ops = expr.Descendants().Count(e => !e.HasElements && string.IsNullOrWhiteSpace(e.Value));
        return Math.Clamp(6 * chars + 9 * ops + 12, 20, 500);
    }

    private static double ParseDouble(string? s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;

    private static long ParseLong(string? s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static string Fmt(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
