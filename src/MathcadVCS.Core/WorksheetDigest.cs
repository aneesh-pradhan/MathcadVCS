using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MathcadVCS.Core;

/// <summary>
/// Mathcad 14/15 writes a <c>&lt;?validation-md5-digest HEX?&gt;</c> processing instruction into every .xmcd.
/// The digest is the MD5 of the file's text with that processing-instruction line (and its line break) removed.
/// Determined empirically against Mathcad 15 (reports 14.1.5.594); see docs/FINDINGS.md.
/// </summary>
public static partial class WorksheetDigest
{
    [GeneratedRegex(@"<\?validation-md5-digest\s+([0-9a-fA-F]{32})\s*\?>(\r\n|\n)?")]
    private static partial Regex DigestPi();

    /// <summary>Returns the digest stored in the file, or null if the file has none.</summary>
    public static string? ReadStored(string text)
    {
        var m = DigestPi().Match(text);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>Computes the digest Mathcad would store for this text.</summary>
    public static string Compute(string text)
    {
        var withoutPi = DigestPi().Replace(text, string.Empty, 1);
        var bytes = new UTF8Encoding(false).GetBytes(withoutPi);
        return Convert.ToHexStringLower(MD5.HashData(bytes));
    }

    /// <summary>Replaces (or inserts after the XML declaration) the digest so Mathcad accepts edited text.</summary>
    public static string Stamp(string text)
    {
        var digest = Compute(text);
        var m = DigestPi().Match(text);
        if (m.Success)
        {
            var lineBreak = m.Groups[2].Success ? m.Groups[2].Value : string.Empty;
            return text.Remove(m.Index, m.Length).Insert(m.Index, $"<?validation-md5-digest {digest}?>{lineBreak}");
        }
        var declEnd = text.StartsWith("<?xml", StringComparison.Ordinal) ? text.IndexOf("?>", StringComparison.Ordinal) : -1;
        if (declEnd < 0) return text;
        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var insertAt = declEnd + 2;
        if (text.AsSpan(insertAt).StartsWith(nl)) insertAt += nl.Length;
        // Digest is computed without the PI line, so inserting it does not change the digest.
        return text.Insert(insertAt, $"<?validation-md5-digest {digest}?>{nl}");
    }
}
