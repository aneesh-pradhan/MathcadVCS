namespace MathcadVCS.Core;

/// <summary>Says in words how a plot changed.</summary>
public static class PlotDiff
{
    /// <summary>The differences, most important first: what is plotted, limits, titles and labels, then looks. Empty if
    /// nothing this reader knows about differs.</summary>
    public static List<string> Describe(PlotInfo before, PlotInfo after)
    {
        var parts = new List<string>();
        var automatic = new List<string>(); // ranges Mathcad adjusted by itself: a consequence, so listed last
        var pairs = new List<(string Name, int Before, int After)>();

        if (before.Axes is { } a && after.Axes is { } b)
        {
            Expressions(before.Plotted, after.Plotted, parts, pairs);
            if (before.XName != after.XName) parts.Add($"{Shape(before)} → {Shape(after)} plot");
            foreach (var name in a.Keys.Where(b.ContainsKey))
            {
                var (old, now) = (a[name], b[name]);
                if (name == after.XName && !old.Expressions.SequenceEqual(now.Expressions))
                    parts.Add($"{name}-axis {List(old.Expressions)} → {List(now.Expressions)}");
                if (old.Expressions.Count == 0 || now.Expressions.Count == 0) continue; // an axis not in use
                var (typedOld, typedNow) = (Limits(old, l => l.Automatic ? "auto" : l.Text), Limits(now, l => l.Automatic ? "auto" : l.Text));
                var (shownOld, shownNow) = (Limits(old, l => l.Text), Limits(now, l => l.Text));
                if (typedOld != typedNow) parts.Add($"{name} limits {typedOld} → {typedNow}");
                else if (shownOld != shownNow) automatic.Add($"{name} range {shownOld} → {shownNow} (automatic)");
                if (!old.Markers.SequenceEqual(now.Markers)) parts.Add($"{name} markers {List(old.Markers)} → {List(now.Markers)}");
            }
        }
        else pairs.AddRange(Enumerable.Range(0, Math.Min(before.Traces.Count, after.Traces.Count)).Select(i => ($"trace {i + 1}", i, i)));

        Text("title", before.Title, after.Title, parts);
        foreach (var name in before.Formats.Keys.Where(after.Formats.ContainsKey))
        {
            var (old, now) = (before.Formats[name], after.Formats[name]);
            Text($"{name}-axis label", old.Label, now.Label, parts);
            if (old.Log != now.Log) parts.Add($"{name}-axis now {(now.Log ? "logarithmic" : "linear")}");
            if (old.GridLines != now.GridLines) parts.Add($"{name} grid lines {(now.GridLines ? "on" : "off")}");
        }
        if (before.LegendShown != after.LegendShown) parts.Add(after.LegendShown ? "legend shown" : "legend hidden");

        foreach (var (name, i, j) in pairs)
        {
            if (i >= before.Traces.Count || j >= after.Traces.Count) continue;
            var (old, now) = (before.Traces[i], after.Traces[j]);
            var looks = new List<string>();
            if (old.Color != now.Color) looks.Add($"{old.Color} → {now.Color}");
            if (old.Type != now.Type) looks.Add($"{old.Type} → {now.Type}");
            if (old.Line != now.Line) looks.Add($"line {old.Line} → {now.Line}");
            if (old.Symbol != now.Symbol) looks.Add($"symbol {old.Symbol} → {now.Symbol}");
            if (old.Weight != now.Weight) looks.Add($"weight {old.Weight} → {now.Weight}");
            Text("legend text", old.LegendLabel, now.LegendLabel, looks);
            if (looks.Count > 0) parts.Add($"{name}: {string.Join(", ", looks)}");
        }
        parts.AddRange(automatic);
        return parts;
    }

    /// <summary>Pairs traces plotting the same thing, then ones in the same position; the rest were added or removed.</summary>
    private static void Expressions(IReadOnlyList<string> before, IReadOnlyList<string> after, List<string> parts, List<(string, int, int)> pairs)
    {
        var old = Enumerable.Range(0, before.Count).ToList();
        var now = Enumerable.Range(0, after.Count).ToList();
        foreach (var j in now.ToList())
        {
            // The same expression can be plotted twice (against different x), so prefer the same position.
            var i = old.Contains(j) && before[j] == after[j] ? j : old.FindIndex(k => before[k] == after[j]) is var at and >= 0 ? old[at] : -1;
            if (i < 0) continue;
            old.Remove(i);
            now.Remove(j);
            pairs.Add((after[j], i, j));
        }
        foreach (var j in now.Where(old.Contains).ToList())
        {
            old.Remove(j);
            now.Remove(j);
            pairs.Add((after[j], j, j));
            parts.Add($"trace {before[j]} → {after[j]}");
        }
        parts.AddRange(now.Select(j => $"added trace {after[j]}"));
        parts.AddRange(old.Select(i => $"removed trace {before[i]}"));
    }

    private static string Shape(PlotInfo p) => p.XName == "θ" ? "polar" : "X-Y";

    private static string List(IReadOnlyList<string> items) => items.Count == 0 ? "(none)" : string.Join(", ", items);

    private static string Limits(PlotAxis a, Func<PlotLimit, string> show) =>
        $"{(a.Lower is null ? "" : show(a.Lower))}..{(a.Upper is null ? "" : show(a.Upper))}";

    private static void Text(string what, string before, string after, List<string> parts)
    {
        if (before == after) return;
        parts.Add(before.Length == 0 ? $"added {what} “{after}”" : after.Length == 0 ? $"removed {what} “{before}”" : $"{what} “{before}” → “{after}”");
    }
}
