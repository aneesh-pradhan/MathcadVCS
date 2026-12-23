using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace MathcadVCS.Core;

/// <summary>A worksheet to show in the browser reader.</summary>
/// <param name="Extension">Its file extension, which tells a zipped .xmcdz from an .xmcd.</param>
/// <param name="Name">Shown as its name.</param>
public sealed record ReaderSheet(byte[] Bytes, string Extension, string Name);

/// <summary>
/// The browser reader (web/index.html, built into this assembly) with one worksheet inside it, or two to compare. The page
/// can't load files by itself, and its security policy blocks every request, so the sheets travel in the page.
/// </summary>
public static class WebReader
{
    /// <summary>The worksheets go in before the page's sample sheet.</summary>
    private const string Before = "<script type=\"text/plain\" id=\"sample\">";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Whether the reader can show a file of this kind: XML worksheets, not Mathcad's old binary .mcd.</summary>
    public static bool CanShow(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".xmcd" or ".xmcdz";

    public static string Page(ReaderSheet sheet) => Insert(Embed("given", sheet));

    /// <summary>A page showing two sheets side by side, with the changes from one to the other.</summary>
    /// <exception cref="InvalidDataException">One of them can't be read.</exception>
    public static string ComparePage(ReaderSheet older, ReaderSheet newer)
    {
        var diff = WorksheetDiff.Compare(Read(older), Read(newer));
        // The default encoder escapes <, > and &, so the text can't end the script element.
        var changes = JsonSerializer.Serialize(new
        {
            diff.Summary,
            Same = diff.Same.Select(p => new[] { p.Before.Index, p.After.Index }),
            Changes = diff.Items.Select(i => new
            {
                Kind = i.Kind.ToString().ToLowerInvariant(),
                Type = i.Any.Kind,
                Before = Side(i.Before),
                After = Side(i.After),
                Detail = Detail(i),
            }),
        }, Json);
        return Insert(Embed("older", older) + Embed("newer", newer) + $"<script type=\"text/plain\" id=\"changes\">{changes}</script>\n");
    }

    private static object? Side(DiffRegion? r) => r is null ? null : new { r.Index, Text = r.Display, r.Error };

    /// <summary>What to say about a plot or picture besides where it is, in the words of the history window's change list.</summary>
    private static string? Detail(DiffItem i) => i switch
    {
        { Kind: ChangeKind.Changed, Before.Graphic: { } b, After.Graphic: { } a } => WorksheetDiff.DescribeGraphicChange(i.Any.Kind, b, a),
        { Kind: ChangeKind.Moved } => null,
        _ => i.Any.Graphic?.PlotSummary,
    };

    private static List<DiffRegion> Read(ReaderSheet sheet)
    {
        try
        {
            if (WorksheetValidator.ReadWorksheetXml(sheet.Bytes, sheet.Extension) is { } xml) return WorksheetDiff.ReadRegions(xml);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            throw new InvalidDataException($"Can't compare: {sheet.Name} is not readable. {ex.Message}", ex);
        }
        throw new InvalidDataException($"Can't compare: {sheet.Name} is not an XML worksheet.");
    }

    private static string Embed(string id, ReaderSheet sheet) =>
        $"<script type=\"text/plain\" id=\"{id}\" data-name=\"{WebUtility.HtmlEncode(sheet.Name)}\">{Convert.ToBase64String(sheet.Bytes)}</script>\n";

    /// <summary>The XML of the page's own sample sheet.</summary>
    public static string SampleSheet()
    {
        var page = ReadPage();
        var start = page.IndexOf(Before, StringComparison.Ordinal) + Before.Length;
        return page[start..page.IndexOf("</script>", start, StringComparison.Ordinal)].Trim();
    }

    private static string ReadPage()
    {
        using var stream = typeof(WebReader).Assembly.GetManifestResourceStream("reader.html")!;
        return new StreamReader(stream, Encoding.UTF8).ReadToEnd();
    }

    private static string Insert(string sheets)
    {
        var page = ReadPage();
        var at = page.IndexOf(Before, StringComparison.Ordinal);
        if (at < 0) throw new InvalidOperationException("The reader page has no place for a sheet.");
        return page.Insert(at, sheets);
    }
}
