namespace MathcadVCS.Core;

/// <summary>
/// Turns Mathcad's raw IMathInterface.ErrorMsg into readable text. Mathcad returns tab-separated tokens rather than
/// the message it shows on screen, e.g. "bad_variable\tdoc_mc_nope\tdoc_mc_nope\t\tvalue_zone\t" for an undefined
/// variable named "nope": an error code, then arguments with a "doc_mc_" prefix, then a "*_zone" location marker.
/// </summary>
public static class RegionErrorText
{
    private static readonly Dictionary<string, string> KnownCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bad_variable"] = "undefined variable",
    };

    public static string Format(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "error";
        var tokens = raw.Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return "error";
        if (tokens.Length == 1 && tokens[0].Contains(' ')) return tokens[0]; // already prose

        var code = tokens[0];
        var text = KnownCodes.TryGetValue(code, out var known) ? known : code.Replace('_', ' ');
        var args = tokens.Skip(1)
            .Where(t => !t.EndsWith("_zone", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.StartsWith("doc_mc_", StringComparison.OrdinalIgnoreCase) ? t["doc_mc_".Length..] : t)
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return args.Count == 0 ? text : $"{text}: {string.Join(", ", args)}";
    }
}
