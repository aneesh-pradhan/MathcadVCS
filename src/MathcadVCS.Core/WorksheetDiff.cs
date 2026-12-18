using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MathcadVCS.Core;

public enum ChangeKind { Added, Removed, Changed, Moved }

/// <summary>One region of a worksheet, reduced to what the diff compares and shows.</summary>
/// <param name="Kind">"Equation", "Text", or the element name of other regions ("plot", "picture", …).</param>
/// <param name="Display">One-line readable form: the equation as text, the text's words, or "[plot]".</param>
/// <param name="Key">What must be equal for two regions to count as the same content.</param>
/// <param name="DefinedName">For a definition, what it defines ("F", "f(x)"); used to pair edited equations.</param>
public sealed record DiffRegion(string Kind, string Display, string Key, double Left, double Top, string? DefinedName, string? Error);

public sealed record DiffItem(ChangeKind Kind, DiffRegion? Before, DiffRegion? After)
{
    public DiffRegion Any => After ?? Before!;
}

public sealed record WorksheetDiffResult(IReadOnlyList<DiffItem> Items, int Unchanged)
{
    public int Count(ChangeKind k) => Items.Count(i => i.Kind == k);

    public string Summary =>
        Items.Count == 0 ? "No changes to equations or text."
        : string.Join(", ", new[] { (ChangeKind.Changed, "changed"), (ChangeKind.Added, "added"), (ChangeKind.Removed, "removed"), (ChangeKind.Moved, "moved") }
            .Where(p => Count(p.Item1) > 0).Select(p => $"{Count(p.Item1)} {p.Item2}"));

    /// <summary>The change list as lines of text: "+ added", "− removed", "~ before  →  after", "↕ moved".</summary>
    public IEnumerable<string> Lines()
    {
        foreach (var i in Items.Where(i => i.Kind != ChangeKind.Moved))
        {
            var label = i.Any.Kind == "Equation" ? "" : $"[{i.Any.Kind.ToLowerInvariant()}] ";
            yield return i.Kind switch
            {
                ChangeKind.Added => $"+ {label}{i.After!.Display}{Err(i.After)}",
                ChangeKind.Removed => $"− {label}{i.Before!.Display}",
                _ => $"~ {label}{i.Before!.Display}   →   {i.After!.Display}{Err(i.After)}",
            };
        }
        var moved = Items.Where(i => i.Kind == ChangeKind.Moved).ToList();
        if (moved.Count > 0)
            yield return $"↕ moved: {string.Join(", ", moved.Take(5).Select(m => Short(m.After!.Display)))}{(moved.Count > 5 ? $" and {moved.Count - 5} more" : "")}";

        static string Err(DiffRegion r) => r.Error is { Length: > 0 } e ? $"   ⚠ {e}" : "";
        static string Short(string s) => s.Length > 30 ? s[..29] + "…" : s;
    }
}

/// <summary>
/// Compares two Mathcad 14/15 XML worksheets region by region and reports which equations and text were added, removed,
/// changed or moved. Regions are paired by identical content first (anywhere on the page), then by what an equation
/// defines, then by position. Region ids are not used: save-free snapshots and Mathcad renumber them.
/// </summary>
public static partial class WorksheetDiff
{
    private static readonly XNamespace Ws = "http://schemas.mathsoft.com/worksheet30";
    private const double SamePlace = 3;   // points; closer than this is "not moved"
    private const double NearbyPlace = 36; // points; an edited region usually stays this close

    public static WorksheetDiffResult Compare(string olderXml, string newerXml) =>
        Compare(ReadRegions(olderXml), ReadRegions(newerXml));

    public static WorksheetDiffResult Compare(IReadOnlyList<DiffRegion> older, IReadOnlyList<DiffRegion> newer)
    {
        var before = older.ToList();
        var after = newer.ToList();
        var items = new List<DiffItem>();
        var unchanged = 0;

        // 1. Same content: unchanged, or moved.
        foreach (var a in after.ToList())
        {
            var b = before.Where(x => x.Kind == a.Kind && x.Key == a.Key).OrderBy(x => Distance(x, a)).FirstOrDefault();
            if (b is null) continue;
            before.Remove(b);
            after.Remove(a);
            if (Distance(a, b) <= SamePlace) unchanged++;
            else items.Add(new DiffItem(ChangeKind.Moved, b, a));
        }

        // 2. Equations that define the same name were edited.
        foreach (var a in after.Where(x => x.DefinedName is not null).ToList())
        {
            var b = before.Where(x => x.DefinedName == a.DefinedName).OrderBy(x => Distance(x, a)).FirstOrDefault();
            if (b is null) continue;
            before.Remove(b);
            after.Remove(a);
            items.Add(new DiffItem(ChangeKind.Changed, b, a));
        }

        // 3. Same kind of region at (nearly) the same place was edited. Definitions of two different names are not
        // paired: that reads better as one removed and one added.
        foreach (var a in after.ToList())
        {
            var b = before.Where(x => x.Kind == a.Kind && Distance(x, a) <= NearbyPlace && (x.DefinedName is null || a.DefinedName is null))
                .OrderBy(x => Distance(x, a)).FirstOrDefault();
            if (b is null) continue;
            before.Remove(b);
            after.Remove(a);
            items.Add(new DiffItem(ChangeKind.Changed, b, a));
        }

        items.AddRange(after.Select(a => new DiffItem(ChangeKind.Added, null, a)));
        items.AddRange(before.Select(b => new DiffItem(ChangeKind.Removed, b, null)));
        var ordered = items.OrderBy(i => i.Kind == ChangeKind.Moved).ThenBy(i => i.Any.Top).ThenBy(i => i.Any.Left).ToList();
        return new WorksheetDiffResult(ordered, unchanged);
    }

    /// <summary>Every region of a worksheet, including those inside collapsible areas.</summary>
    public static List<DiffRegion> ReadRegions(string worksheetXml)
    {
        var root = XDocument.Parse(worksheetXml).Root;
        if (root is null || root.Name != Ws + "worksheet") throw new InvalidDataException("Not a Mathcad 14/15 XML worksheet.");
        var list = new List<DiffRegion>();
        foreach (var region in root.Element(Ws + "regions")?.Descendants(Ws + "region") ?? [])
        {
            var content = region.Elements().FirstOrDefault(e => e.Name.LocalName is not ("metadata" or "indexes" or "rendering"));
            if (content is null) continue;
            var left = Num(region.Attribute("left")?.Value);
            var top = Num(region.Attribute("top")?.Value);
            switch (content.Name.LocalName)
            {
                case "math" when content.Elements().FirstOrDefault() is { } expr:
                    var key = Canonical(expr);
                    string display, defined;
                    try { display = MathText.Render(expr); defined = MathText.DefinedName(expr) ?? ""; }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { display = key; defined = ""; }
                    list.Add(new DiffRegion("Equation", display, key, left, top, defined.Length > 0 ? defined : null,
                        content.Attribute("error")?.Value));
                    break;
                case "text":
                    var text = Spaces().Replace(string.Concat(content.DescendantNodes().OfType<XText>().Select(t => t.Value + " ")), " ").Trim();
                    list.Add(new DiffRegion("Text", text.Length == 0 ? "(empty text)" : text, "text:" + text, left, top, null, null));
                    break;
                case "area":
                    break; // its regions are listed on their own (Descendants)
                default:
                    var other = new XElement(content);
                    other.Descendants().Where(d => d.Attribute("item-idref") is not null).Remove();
                    list.Add(new DiffRegion(content.Name.LocalName, $"[{content.Name.LocalName}]", Canonical(other), left, top, null, null));
                    break;
            }
        }
        return list;
    }

    /// <summary>XML without insignificant whitespace or namespace-prefix differences.</summary>
    private static string Canonical(XElement e)
    {
        var copy = new XElement(e);
        foreach (var t in copy.DescendantNodes().OfType<XText>().Where(t => string.IsNullOrWhiteSpace(t.Value)).ToList()) t.Remove();
        foreach (var a in copy.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration).ToList()) a.Remove();
        return Strip(copy);

        static string Strip(XElement x) =>
            $"<{x.Name}{string.Concat(x.Attributes().Select(a => $" {a.Name.LocalName}=\"{a.Value}\""))}>" +
            string.Concat(x.Nodes().Select(n => n is XElement c ? Strip(c) : n.ToString())) + $"</{x.Name.LocalName}>";
    }

    private static double Distance(DiffRegion a, DiffRegion b) => Math.Sqrt(Math.Pow(a.Left - b.Left, 2) + Math.Pow(a.Top - b.Top, 2));

    private static double Num(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
