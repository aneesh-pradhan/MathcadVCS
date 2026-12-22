using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MathcadVCS.Core;

public enum ChangeKind { Added, Removed, Changed, Moved }

/// <summary>One region of a worksheet, reduced to what the diff compares and shows.</summary>
/// <param name="Kind">"Equation", "Text", "3D plot", or the element name of other regions ("plot", "picture", …).</param>
/// <param name="Display">One-line readable form: the equation as text, the text's words, or for a plot or picture,
/// where it is ("below “F := m·a”").</param>
/// <param name="Key">What must be equal for two regions to count as the same content.</param>
/// <param name="DefinedName">For a definition, what it defines ("F", "f(x)"); used to pair edited equations.</param>
public sealed record DiffRegion(string Kind, string Display, string Key, double Left, double Top, string? DefinedName, string? Error)
{
    /// <summary>For plots, pictures and other embedded objects: what can be said about their content.</summary>
    public GraphicInfo? Graphic { get; init; }

    /// <summary>The bare names a definition gives a value to ("f" for f(x)), or a component's outputs; empty for everything else.</summary>
    public IReadOnlyCollection<string> Defines { get; init; } = [];

    /// <summary>The names a definition, component or plot uses, or null if a plot's expressions can't be read.</summary>
    public IReadOnlyCollection<string>? Uses { get; init; } = [];

    /// <summary>For equations and text: a hash of Mathcad's stored picture of the region, or null if it has none.</summary>
    public string? DrawingHash { get; init; }

    /// <summary>Which region of the sheet this is, counting every &lt;region&gt; element in document order from 0.</summary>
    public int Index { get; init; } = -1;
}

/// <summary>
/// The measurable parts of a plot, picture or other embedded object. A change is detected by hash and shown as
/// before/after pictures; for plots it is also itemized, as far as <see cref="PlotReader"/> and
/// <see cref="Plot3DReader"/> can read them.
/// </summary>
/// <param name="ContentHash">Hash of the binary item(s) holding the content (decompressed), not of the cached picture. For
/// plots, only of the part describing the plot, together with a 3D plot's expressions.</param>
/// <param name="Width">Region width in points.</param>
/// <param name="Height">Region height in points.</param>
/// <param name="PixelWidth">A picture's own size in pixels (0 if unknown, e.g. plots).</param>
/// <param name="Image">PNG or JPEG bytes to show: the picture itself, or Mathcad's cached rendering of a plot.</param>
public sealed record GraphicInfo(string ContentHash, double Width, double Height, int PixelWidth, int PixelHeight, byte[]? Image)
{
    /// <summary>What a 2D plot shows; null for anything else, and for plots that can't be read.</summary>
    public PlotInfo? Plot { get; init; }

    /// <summary>What a 3D plot shows; null for anything else.</summary>
    public Plot3DInfo? Plot3D { get; init; }

    /// <summary>What is plotted, or null if unknown or not a plot.</summary>
    public string? PlotSummary => Plot?.Summary ?? Plot3D?.Summary;

    /// <summary>Set on the newer side of a comparison: same plot definition, but drawn from data that changed.</summary>
    public bool DataChanged { get; init; }
}

public sealed record DiffItem(ChangeKind Kind, DiffRegion? Before, DiffRegion? After)
{
    public DiffRegion Any => After ?? Before!;
}

/// <summary>A change as shown in a list.</summary>
/// <param name="Region">The kind of region (see <see cref="DiffRegion"/>); empty for moved regions.</param>
/// <param name="Text">The region; for an edited one, as it was before.</param>
public sealed record ChangeRow(ChangeKind Kind, string Region, string Text)
{
    /// <summary>For edited equations and text: as it is now.</summary>
    public string? NewText { get; init; }
    /// <summary>For plots and pictures: what is plotted, or what changed.</summary>
    public string? Detail { get; init; }
    /// <summary>The error Mathcad shows for the region now.</summary>
    public string? Error { get; init; }
}

public sealed record WorksheetDiffResult(IReadOnlyList<DiffItem> Items, int Unchanged)
{
    /// <summary>The regions that are the same in both sheets and in the same place.</summary>
    public IReadOnlyList<(DiffRegion Before, DiffRegion After)> Same { get; init; } = [];

    public int Count(ChangeKind k) => Items.Count(i => i.Kind == k);

    public string Summary =>
        Items.Count == 0 ? "No changes to equations, text, plots or pictures."
        : string.Join(", ", new[] { (ChangeKind.Changed, "changed"), (ChangeKind.Added, "added"), (ChangeKind.Removed, "removed"), (ChangeKind.Moved, "moved") }
            .Where(p => Count(p.Item1) > 0).Select(p => $"{Count(p.Item1)} {p.Item2}"));

    /// <summary>The change list, one row per change; moved regions share one row at the end.</summary>
    public IEnumerable<ChangeRow> Rows()
    {
        foreach (var i in Items.Where(i => i.Kind != ChangeKind.Moved))
        {
            var row = new ChangeRow(i.Kind, i.Any.Kind, (i.Before ?? i.After)!.Display) { Error = i.After?.Error is { Length: > 0 } e ? e : null };
            yield return i.Kind != ChangeKind.Changed ? row with { Detail = i.Any.Graphic?.PlotSummary }
                : i.Before!.Graphic is { } g1 && i.After!.Graphic is { } g2
                    ? row with { Text = i.After.Display, Detail = WorksheetDiff.DescribeGraphicChange(i.Any.Kind, g1, g2), Error = null }
                    : row with { NewText = i.After!.Display };
        }
        var moved = Items.Where(i => i.Kind == ChangeKind.Moved).ToList();
        if (moved.Count > 0)
            yield return new ChangeRow(ChangeKind.Moved, "",
                string.Join(", ", moved.Take(5).Select(m => Short(m.After!.Display))) + (moved.Count > 5 ? $" and {moved.Count - 5} more" : ""));

        static string Short(string s) => s.Length > 30 ? s[..29] + "…" : s;
    }

    /// <summary>The change list as lines of text: "+ added", "− removed", "~ before  →  after", "↕ moved".</summary>
    public IEnumerable<string> Lines() => Rows().Select(r =>
    {
        var text = (r.Region is "Equation" ? "" : $"[{(r.Region == "Text" ? "text" : r.Region)}] ") + r.Text +
            (r.NewText is null ? "" : $"   →   {r.NewText}") + (r.Detail is null ? "" : $": {r.Detail}") + (r.Error is null ? "" : $"   ⚠ {r.Error}");
        return r.Kind switch
        {
            ChangeKind.Added => $"+ {text}",
            ChangeKind.Removed => $"− {text}",
            ChangeKind.Moved => $"↕ moved: {r.Text}",
            _ => $"~ {text}",
        };
    });

    /// <summary>Changes to plots and pictures, in page order, for showing their before/after pictures.</summary>
    public IEnumerable<DiffItem> GraphicChanges() =>
        Items.Where(i => i.Kind != ChangeKind.Moved && (i.Before?.Graphic ?? i.After?.Graphic) is not null);
}

/// <summary>
/// Compares two Mathcad 14/15 XML worksheets region by region and reports which equations and text were added, removed,
/// changed or moved. Regions are paired by identical content first (anywhere on the page), then by what an equation
/// defines, then by position. Region ids are not used: save-free snapshots and Mathcad renumber them.
/// A plot whose own definition is the same still counts as changed if its data did: its stored picture differs, and
/// either both sheets were drawn by the same Mathcad (see <see cref="SameRenderer"/>) or something the plot uses
/// changed (see <see cref="AffectedNames"/>).
/// </summary>
public static partial class WorksheetDiff
{
    private static readonly XNamespace Ws = "http://schemas.mathsoft.com/worksheet30";
    private const string Plot3DKind = "3D plot";
    private const double SamePlace = 3;   // points; closer than this is "not moved"
    private const double NearbyPlace = 36; // points; an edited region usually stays this close
    private const double PlotResize = 0.05; // share of its size; Mathcad itself varies a plot's region by less

    public static WorksheetDiffResult Compare(string olderXml, string newerXml) =>
        Compare(ReadRegions(olderXml), ReadRegions(newerXml));

    public static WorksheetDiffResult Compare(IReadOnlyList<DiffRegion> older, IReadOnlyList<DiffRegion> newer)
    {
        var before = older.ToList();
        var after = newer.ToList();
        var items = new List<DiffItem>();
        var same = new List<(DiffRegion Before, DiffRegion After)>();
        var redrawn = new List<(DiffRegion Before, DiffRegion After)>();
        var (samePictures, comparedPictures) = (0, 0);

        // 1. Same content: unchanged, or moved.
        foreach (var a in after.ToList())
        {
            var b = before.Where(x => x.Kind == a.Kind && x.Key == a.Key).OrderBy(x => Distance(x, a)).FirstOrDefault();
            if (b is null) continue;
            before.Remove(b);
            after.Remove(a);
            if (a.DrawingHash is not null && b.DrawingHash is not null)
            {
                comparedPictures++;
                if (a.DrawingHash == b.DrawingHash) samePictures++;
            }
            if (a.Kind is "plot" or Plot3DKind && (PictureDiffers(b.Graphic, a.Graphic) || Resized(a.Kind, b.Graphic!, a.Graphic!)))
                redrawn.Add((b, a)); // decided below, once the changed equations are known
            else if (Distance(a, b) <= SamePlace) same.Add((b, a));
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

        // 4. Plots with the same definition but another stored picture or size. One Mathcad redraws the same data to
        // identical bytes, so there the picture is proof. Another computer's Mathcad draws everything a little
        // differently; then something the plot depends on must have changed too.
        if (redrawn.Count > 0)
        {
            var affected = AffectedNames(items, older.Concat(newer));
            var sameRenderer = SameRenderer(samePictures, comparedPictures);
            foreach (var (b, a) in redrawn)
            {
                var resized = Resized(a.Kind, b.Graphic!, a.Graphic!);
                var dataChanged = PictureDiffers(b.Graphic, a.Graphic) &&
                    ((sameRenderer && !resized) || (affected.Count > 0 && (a.Uses is null || a.Uses.Any(affected.Contains))));
                if (dataChanged || resized)
                    items.Add(new DiffItem(ChangeKind.Changed, b, a with { Graphic = a.Graphic! with { DataChanged = dataChanged } }));
                else if (Distance(a, b) <= SamePlace) same.Add((b, a));
                else items.Add(new DiffItem(ChangeKind.Moved, b, a));
            }
        }
        var ordered = items.OrderBy(i => i.Kind == ChangeKind.Moved).ThenBy(i => i.Any.Top).ThenBy(i => i.Any.Left).ToList();
        return new WorksheetDiffResult(ordered, same.Count) { Same = same };
    }

    private static bool PictureDiffers(GraphicInfo? before, GraphicInfo? after) =>
        before?.Image is { } then && after?.Image is { } now && !now.AsSpan().SequenceEqual(then);

    /// <summary>
    /// Whether both sheets were drawn by the same Mathcad, judged by the pictures of equations and text that didn't
    /// change: nearly all are identical then, and hardly any after a sheet comes from another computer.
    /// </summary>
    private static bool SameRenderer(int same, int compared) => compared > 0 && same * 4 >= compared * 3;

    /// <summary>
    /// Whether a plot or picture was resized. Mathcad changes a plot's region size by itself: it depends on the zoom the
    /// sheet was saved at and on how wide the axis numbers are. So a plot counts only if the change is sizable and its
    /// picture, if stored, has another size too.
    /// </summary>
    private static bool Resized(string kind, GraphicInfo before, GraphicInfo after)
    {
        var (dw, dh) = (Math.Abs(before.Width - after.Width), Math.Abs(before.Height - after.Height));
        if (kind is not ("plot" or Plot3DKind)) return dw > 0.5 || dh > 0.5;
        if (before.Image is not null && after.Image is not null && ImageSize(before.Image) == ImageSize(after.Image)) return false;
        return dw > PlotResize * before.Width || dh > PlotResize * before.Height;
    }

    /// <summary>
    /// Names whose value may differ: those of added, removed and edited definitions, and of every definition that uses
    /// one of them, directly or through others.
    /// </summary>
    private static HashSet<string> AffectedNames(IEnumerable<DiffItem> items, IEnumerable<DiffRegion> regions)
    {
        var affected = items.Where(i => i.Kind != ChangeKind.Moved)
            .SelectMany(i => (i.Before?.Defines ?? []).Concat(i.After?.Defines ?? [])).ToHashSet();
        var pending = regions.Where(r => r.Defines.Count > 0).ToList();
        while (affected.Count > 0 && pending.RemoveAll(r =>
               {
                   if (r.Uses is null || !r.Uses.Any(affected.Contains)) return false;
                   affected.UnionWith(r.Defines);
                   return true;
               }) > 0) { }
        return affected;
    }

    /// <summary>What a definition or component defines and uses, by bare name. A function's own parameters count as neither.</summary>
    private static (HashSet<string> Defines, HashSet<string> Uses) Names(XElement expr)
    {
        // A component (Excel table, slider, …) reads its inputs and sets its outputs.
        if (expr.Name.LocalName == "component")
            return (Ids(expr.Elements().Where(e => e.Name.LocalName == "outputs")), Ids(expr.Elements().Where(e => e.Name.LocalName == "inputs")));
        if (expr.Name.LocalName is not ("define" or "globalDefine") || expr.Elements().FirstOrDefault() is not { } target) return ([], []);
        var parameters = Ids(target.Elements().Where(e => e.Name.LocalName == "boundVars"));
        var defines = Ids([target]);
        var uses = Ids(expr.Elements().Skip(1));
        defines.ExceptWith(parameters);
        uses.ExceptWith(parameters);
        return (defines, uses);

        static HashSet<string> Ids(IEnumerable<XElement> within) =>
            [.. within.DescendantsAndSelf().Where(e => e.Name.LocalName == "id").Select(MathText.Render)];
    }

    /// <summary>Every region of a worksheet, including those inside collapsible areas.</summary>
    public static List<DiffRegion> ReadRegions(string worksheetXml)
    {
        var root = XDocument.Parse(worksheetXml).Root;
        if (root is null || root.Name != Ws + "worksheet") throw new InvalidDataException("Not a Mathcad 14/15 XML worksheet.");
        var list = new List<DiffRegion>();
        var items = new BinaryItems(root.Element(Ws + "binaryContent"));
        foreach (var (index, region) in (root.Element(Ws + "regions")?.Descendants(Ws + "region") ?? []).Index())
        {
            var content = region.Elements().FirstOrDefault(e => e.Name.LocalName is not ("metadata" or "indexes" or "rendering"));
            if (content is null) continue;
            var count = list.Count;
            var left = Num(region.Attribute("left")?.Value);
            var top = Num(region.Attribute("top")?.Value);
            var drawing = items.Bytes(region.Element(Ws + "rendering")?.Attribute("item-idref")?.Value) is { } picture
                ? Convert.ToHexString(SHA256.HashData(picture), 0, 12) : null;
            switch (content.Name.LocalName)
            {
                case "math" when content.Elements().FirstOrDefault() is { } expr:
                    var key = Canonical(expr);
                    string display, defined;
                    try { display = MathText.Render(expr); defined = MathText.DefinedName(expr) ?? ""; }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { display = key; defined = ""; }
                    var (defines, uses) = Names(expr);
                    list.Add(new DiffRegion("Equation", display, key, left, top, defined.Length > 0 ? defined : null,
                        content.Attribute("error")?.Value) { Defines = defines, Uses = uses, DrawingHash = drawing });
                    break;
                case "text":
                    var text = Spaces().Replace(string.Concat(content.DescendantNodes().OfType<XText>().Select(t => t.Value + " ")), " ").Trim();
                    list.Add(new DiffRegion("Text", text.Length == 0 ? "(empty text)" : text, "text:" + text, left, top, null, null) { DrawingHash = drawing });
                    break;
                case "area":
                    break; // its regions are listed on their own (Descendants)
                default:
                    list.Add(ReadGraphic(region, content, items, left, top));
                    break;
            }
            if (list.Count > count) list[^1] = list[^1] with { Index = index };
        }
        // Say where each plot or picture is, by the nearest equation or text above it.
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Graphic is null) continue;
            var r = list[i];
            var above = list.Where(o => o.Graphic is null && o.Top < r.Top)
                .OrderByDescending(o => o.Top).ThenBy(o => Math.Abs(o.Left - r.Left)).FirstOrDefault();
            list[i] = r with { Display = above is null ? "at the top of the sheet" : $"below “{Short(above.Display)}”" };
        }
        return list;

        static string Short(string s) => s.Length > 40 ? s[..39] + "…" : s;
    }

    /// <summary>
    /// A plot, picture or other embedded object. Its XML only points into &lt;binaryContent&gt; (item-idref), and item
    /// numbers change between saves, so each reference is replaced by a hash of the item it points to.
    /// </summary>
    private static DiffRegion ReadGraphic(XElement region, XElement content, BinaryItems items, double left, double top)
    {
        var kind = content.Name.LocalName;
        if (kind == "component" && Plot3DReader.IsPlotClass((content.Attribute("clsid-buddy") ?? content.Attribute("clsid"))?.Value)) kind = Plot3DKind;
        var copy = new XElement(content);
        var hashes = new List<string>();
        foreach (var a in copy.DescendantsAndSelf().Attributes("item-idref").ToList())
        {
            var hash = items.Hash(a.Value, kind);
            hashes.Add(hash);
            a.Value = hash;
        }
        var width = Num(region.Attribute("width")?.Value);
        var height = Num(region.Attribute("height")?.Value);
        // A plot's size is compared separately (see Resized): Mathcad varies it without anyone resizing the plot.
        var key = Canonical(copy) + (kind is "plot" or Plot3DKind ? "" : $" size={width:0.##}x{height:0.##}");

        // What to show: a raster picture itself; otherwise (plots, metafiles) Mathcad's cached rendering if it is raster.
        var raster = content.Elements().FirstOrDefault(e => e.Name.LocalName is "png" or "jpg");
        var image = raster is null ? null : items.Bytes(raster.Attribute("item-idref")?.Value);
        var (pw, ph) = ImageSize(image);
        if (image is null || pw == 0)
        {
            var rendering = items.Bytes(region.Element(Ws + "rendering")?.Attribute("item-idref")?.Value);
            image = ImageSize(rendering).Width > 0 ? rendering : null;
            if (raster is null) (pw, ph) = (0, 0);
        }
        Plot3DInfo? plot3D = null;
        if (kind == Plot3DKind)
        {
            var inputs = content.Element(Ws + "inputs")?.Elements().ToList() ?? [];
            // Several plots are a list, or in some sheets a matrix padded with an empty slot.
            if (inputs is [{ } only] && (only.Name.LocalName == "sequence" ||
                                         (only.Name.LocalName == "matrix" && only.Elements().Any(e => e.Name.LocalName == "placeholder"))))
                inputs = [.. only.Elements()];
            plot3D = new Plot3DInfo([.. inputs.Where(e => e.Name.LocalName != "placeholder").Select(MathText.Render)],
                Plot3DReader.TryRead(Plot3DReader.Contents(items.Bytes(content.Attribute("item-idref")?.Value))));
            hashes.AddRange(plot3D.Expressions);
        }
        var graphic = new GraphicInfo(string.Join("+", hashes), width, height, pw, ph, image)
        {
            Plot = kind == "plot" ? PlotReader.TryRead(items.Bytes(content.Attribute("item-idref")?.Value)) : null,
            Plot3D = plot3D,
        };
        var (defines, uses) = Names(content);
        return new DiffRegion(kind, $"[{kind}]", key, left, top, null, null)
        {
            Graphic = graphic, Defines = defines, Uses = kind == "plot" ? graphic.Plot?.Names : uses,
        };
    }

    /// <summary>One line on how a plot or picture changed: its content, its pixel size, its size on the page.</summary>
    public static string DescribeGraphicChange(string kind, GraphicInfo before, GraphicInfo after)
    {
        var parts = new List<string>();
        if (before.ContentHash != after.ContentHash)
        {
            parts.Add(kind switch
            {
                "plot" when before.Plot is { } p1 && after.Plot is { } p2 && (p1.Axes is null) == (p2.Axes is null) => DescribePlot(p1, p2),
                "plot" => "the plot changed (data, traces, axes or formatting)",
                Plot3DKind when before.Plot3D is { } p1 && after.Plot3D is { } p2 => DescribePlot(p1, p2),
                "picture" when before.PixelWidth > 0 && after.PixelWidth > 0 &&
                               (before.PixelWidth, before.PixelHeight) != (after.PixelWidth, after.PixelHeight) =>
                    $"image replaced ({before.PixelWidth}×{before.PixelHeight} px → {after.PixelWidth}×{after.PixelHeight} px)",
                "picture" => "image changed",
                _ => "content changed",
            });
        }
        else if (after.DataChanged) parts.Add("the plotted data changed");
        if (Resized(kind, before, after))
            parts.Add($"resized {before.Width:0.#}×{before.Height:0.#} → {after.Width:0.#}×{after.Height:0.#} pt");
        return parts.Count == 0 ? "display settings changed" : string.Join("; ", parts);
    }

    private static string DescribePlot(PlotInfo before, PlotInfo after)
    {
        var parts = PlotDiff.Describe(before, after);
        // Say so when something changed that isn't in the list: always possible if the expressions couldn't be read.
        if (before.Axes is null) parts.Add(parts.Count == 0 ? "expressions, limits or settings changed" : "expressions or limits may have changed too");
        else if (parts.Count == 0) parts.Add("other plot settings changed");
        return string.Join("; ", parts);
    }

    private static string DescribePlot(Plot3DInfo before, Plot3DInfo after)
    {
        var parts = PlotDiff.Describe(before, after);
        if (before.Settings is null || after.Settings is null) parts.Add(parts.Count == 0 ? "data or settings changed" : "data or settings may have changed too");
        else if (parts.Count == 0) parts.Add("other plot settings changed");
        return string.Join("; ", parts);
    }

    /// <summary>Width and height of PNG or JPEG bytes, read from the header; (0, 0) if not recognized.</summary>
    public static (int Width, int Height) ImageSize(byte[]? b)
    {
        if (b is null) return (0, 0);
        if (b.Length >= 24 && b[0] == 0x89 && b[1] == (byte)'P' && b[2] == (byte)'N' && b[3] == (byte)'G')
            return (BigEndian(b, 16), BigEndian(b, 20));
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < b.Length && b[i] == 0xFF)
            {
                var marker = b[i + 1];
                var len = (b[i + 2] << 8) | b[i + 3];
                // Start-of-frame markers (C0–CF except C4, C8, CC) carry height then width.
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                    return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                i += 2 + len;
            }
        }
        return (0, 0);

        static int BigEndian(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];
    }

    /// <summary>The worksheet's &lt;binaryContent&gt; items, decoded on demand.</summary>
    private sealed class BinaryItems(XElement? binaryContent)
    {
        private readonly Dictionary<string, XElement> _items = (binaryContent?.Elements(Ws + "item") ?? [])
            .Where(i => i.Attribute("item-id") is not null)
            .GroupBy(i => i.Attribute("item-id")!.Value).ToDictionary(g => g.Key, g => g.First());
        private readonly Dictionary<string, byte[]?> _decoded = [];

        public byte[]? Bytes(string? id)
        {
            if (id is null || !_items.TryGetValue(id, out var item)) return null;
            if (_decoded.TryGetValue(id, out var cached)) return cached;
            byte[]? bytes;
            try
            {
                bytes = Convert.FromBase64String(Spaces().Replace(item.Value, ""));
                if (string.Equals(item.Attribute("content-encoding")?.Value, "gzip", StringComparison.OrdinalIgnoreCase))
                {
                    using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                    using var ms = new MemoryStream();
                    gz.CopyTo(ms);
                    bytes = ms.ToArray(); // compare content, not the gzip header (which holds a timestamp)
                }
            }
            catch (Exception ex) when (ex is FormatException or InvalidDataException) { bytes = null; }
            return _decoded[id] = bytes;
        }

        /// <summary>For plots, leaves out the parts that change when the plot is only moved or resized.</summary>
        public string Hash(string id, string kind)
        {
            if (Bytes(id) is not { } b) return "missing";
            var part = kind switch
            {
                "plot" => PlotReader.Definition(b),
                Plot3DKind when Plot3DReader.Contents(b) is { Length: > 12 } settings => settings.AsSpan(12), // after version and size
                _ => b,
            };
            return Convert.ToHexString(SHA256.HashData(part), 0, 12);
        }
    }

    /// <summary>
    /// XML without insignificant whitespace, namespace-prefix differences or style="default" (Mathcad writes it in
    /// some files and leaves it out when it re-saves them; both mean the same).
    /// </summary>
    private static string Canonical(XElement e)
    {
        var copy = new XElement(e);
        foreach (var t in copy.DescendantNodes().OfType<XText>().Where(t => string.IsNullOrWhiteSpace(t.Value)).ToList()) t.Remove();
        foreach (var a in copy.DescendantsAndSelf().Attributes()
                     .Where(a => a.IsNamespaceDeclaration || (a.Name == "style" && a.Value == "default")).ToList()) a.Remove();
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
