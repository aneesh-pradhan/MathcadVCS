using System.Net;
using System.Text;

namespace MathcadVCS.Core;

/// <summary>
/// The browser reader (web/index.html, built into this assembly) with a worksheet inside it. The page can't load files by
/// itself, and its security policy blocks every request, so the sheet travels in the page.
/// </summary>
public static class WebReader
{
    /// <summary>The worksheet goes in before the page's sample sheet.</summary>
    private const string Before = "<script type=\"text/plain\" id=\"sample\">";

    /// <summary>Whether the reader can show a file of this kind: XML worksheets, not Mathcad's old binary .mcd.</summary>
    public static bool CanShow(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".xmcd" or ".xmcdz";

    /// <param name="name">Shown as the sheet's name.</param>
    public static string Page(byte[] worksheet, string name)
    {
        using var stream = typeof(WebReader).Assembly.GetManifestResourceStream("reader.html")!;
        var page = new StreamReader(stream, Encoding.UTF8).ReadToEnd();
        var at = page.IndexOf(Before, StringComparison.Ordinal);
        if (at < 0) throw new InvalidOperationException("The reader page has no place for a sheet.");
        return page.Insert(at, $"<script type=\"text/plain\" id=\"given\" data-name=\"{WebUtility.HtmlEncode(name)}\">{Convert.ToBase64String(worksheet)}</script>\n");
    }
}
