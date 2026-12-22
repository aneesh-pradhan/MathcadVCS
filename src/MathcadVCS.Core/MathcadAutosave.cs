using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MathcadVCS.Core;

/// <summary>
/// What the files in Mathcad's own autosave folder say about themselves. A saved sheet's autosave is named after its full
/// path ("C#C#Shw#Shw3#Dxmcd.xmcd" is C:\hw\hw3.xmcd), a never-saved one "document2.xmcd" for Untitled:2.
/// </summary>
public static partial class MathcadAutosave
{
    /// <summary>
    /// The path of the worksheet an autosave file belongs to, or null if the name isn't an encoded path or uses an
    /// escape other than the four that are known (#C is ":", #S is "\", #D is ".", ## is "#").
    /// </summary>
    public static string? SourcePath(string autosaveFileName)
    {
        var name = Path.GetFileNameWithoutExtension(autosaveFileName);
        if (!name.Contains('#') || Escape().Replace(name, "").Contains('#')) return null;
        var path = Escape().Replace(name, m => m.Value[1] switch { 'C' => ":", 'S' => "\\", 'D' => ".", _ => "#" });
        return Path.IsPathFullyQualified(path) ? path : null;
    }

    /// <summary>The name Mathcad shows for the never-saved sheet an autosave file belongs to ("Untitled:2"), or null.</summary>
    public static string? UntitledName(string autosaveFileName) =>
        DocumentNumber().Match(Path.GetFileName(autosaveFileName)) is { Success: true } m ? $"Untitled:{m.Groups[1].Value}" : null;

    /// <summary>
    /// A hash of a worksheet's content that is equal for an autosave and a snapshot of the same state. Autosaves leave out
    /// the pictures of regions, which also renumbers the binary items, so pictures are ignored and each reference to an
    /// item is replaced by what it refers to.
    /// </summary>
    public static string Fingerprint(byte[] bytes, string extension)
    {
        try
        {
            if (WorksheetValidator.ReadWorksheetXml(bytes, extension) is not { } xml || XDocument.Parse(xml).Root is not { } root)
                return HistoryStore.ContentHash(bytes);
            var ns = root.Name.Namespace;
            var items = (root.Element(ns + "binaryContent")?.Elements(ns + "item") ?? [])
                .GroupBy(i => i.Attribute("item-id")?.Value ?? "").ToDictionary(g => g.Key, g => ItemHash(g.First()));
            root.Element(ns + "binaryContent")?.Remove();
            root.Descendants(ns + "rendering").Remove();
            root.Descendants(ns + "identityInfo").Remove();
            foreach (var a in root.DescendantsAndSelf().Attributes("item-idref").ToList()) a.Value = items.GetValueOrDefault(a.Value, "missing");
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToString())));
        }
        catch (XmlException) { return HistoryStore.ContentHash(bytes); }
    }

    private static string ItemHash(XElement item)
    {
        try
        {
            var bytes = Convert.FromBase64String(item.Value);
            if (!string.Equals(item.Attribute("content-encoding")?.Value, "gzip", StringComparison.OrdinalIgnoreCase))
                return Convert.ToHexStringLower(SHA256.HashData(bytes));
            using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
            return Convert.ToHexStringLower(SHA256.HashData(gz)); // decompressed: the gzip header holds a timestamp
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException) { return "unreadable"; }
    }

    [GeneratedRegex("#[CSD#]")]
    private static partial Regex Escape();

    [GeneratedRegex(@"^document(\d+)\.xmcd$", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentNumber();
}
