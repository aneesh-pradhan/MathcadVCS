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
            Expressions(before.Plotted, after.Plotted, "trace ", parts, pairs);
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

    /// <summary>The same for a 3D plot.</summary>
    public static List<string> Describe(Plot3DInfo before, Plot3DInfo after)
    {
        var parts = new List<string>();
        var pairs = new List<(string Name, int Before, int After)>();
        Expressions(before.Expressions, after.Expressions, "", parts, pairs);
        if (before.Settings is not { } a || after.Settings is not { } b) return parts;

        // Settings are stored one per expression, normally; if not, go by position.
        if (a.Items.Count != before.Expressions.Count || b.Items.Count != after.Expressions.Count)
            pairs = [.. Enumerable.Range(0, Math.Min(a.Items.Count, b.Items.Count)).Select(i => ($"plot {i + 1}", i, i))];
        foreach (var (name, i, j) in pairs)
        {
            var (old, now) = (a.Items[i], b.Items[j]);
            var looks = new List<string>();
            if (old.Type != now.Type) looks.Add($"{old.Type} → {now.Type}");
            if (old.QuickPlot != now.QuickPlot && old.QuickPlot is not null && now.QuickPlot is not null) looks.Add($"plotted over {old.QuickPlot} → {now.QuickPlot}");
            if (old.Colormap != now.Colormap) looks.Add($"colormap {old.Colormap} → {now.Colormap}");
            if (looks.Count > 0) parts.Add($"{name}: {string.Join(", ", looks)}");
        }

        var automatic = new List<string>();
        foreach (var name in new[] { "x", "y", "z" })
        {
            var (old, now) = (a.Axes[name], b.Axes[name]);
            var (shownOld, shownNow) = (Range(old), Range(now));
            if (old.Automatic && now.Automatic)
            {
                if (shownOld != shownNow) automatic.Add($"{name} range {shownOld} → {shownNow} (automatic)");
            }
            else if (old.Automatic != now.Automatic || shownOld != shownNow)
                parts.Add($"{name} limits {(old.Automatic ? "auto" : shownOld)} → {(now.Automatic ? "auto" : shownNow)}");
        }
        Text("title", a.Title, b.Title, parts);
        foreach (var name in new[] { "x", "y", "z" })
        {
            var (old, now) = (a.Axes[name], b.Axes[name]);
            Text($"{name}-axis label", old.Label, now.Label, parts);
            if (old.Numbers != now.Numbers) parts.Add($"{name}-axis numbers {(now.Numbers ? "on" : "off")}");
        }
        if (a.AxisStyle != b.AxisStyle) parts.Add($"axes {a.AxisStyle} → {b.AxisStyle}");
        if (a.Box != b.Box) parts.Add($"box {(b.Box ? "on" : "off")}");
        if (a.Border != b.Border) parts.Add($"border {(b.Border ? "on" : "off")}");
        if (a.EqualScales != b.EqualScales) parts.Add($"equal scales {(b.EqualScales ? "on" : "off")}");
        if (a.Rotation.Zip(b.Rotation).Any(r => Math.Abs(Math.IEEERemainder(r.First - r.Second, 2 * Math.PI)) > 0.01)) parts.Add("rotated");
        if (Math.Abs(a.Zoom - b.Zoom) > 0.005) parts.Add("zoomed");
        parts.AddRange(automatic);
        return parts;

        static string Range(Plot3DAxis axis) => $"{Plot3DReader.Number(axis.Lower)}..{Plot3DReader.Number(axis.Upper)}";
    }

    /// <summary>Pairs traces plotting the same thing, then ones in the same position; the rest were added or removed.</summary>
    private static void Expressions(IReadOnlyList<string> before, IReadOnlyList<string> after, string noun, List<string> parts,
        List<(string, int, int)> pairs)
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
            parts.Add($"{noun}{before[j]} → {after[j]}");
        }
        parts.AddRange(now.Select(j => $"added {noun}{after[j]}"));
        parts.AddRange(old.Select(i => $"removed {noun}{before[i]}"));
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
