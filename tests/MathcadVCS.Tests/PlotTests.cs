using System.Text;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

/// <summary>Writes plot items in Mathcad 15's layout (docs/FINDINGS.md), so these tests don't need Mathcad.</summary>
internal sealed class PlotWriter
{
    public abstract record Expr(int Flags);
    public sealed record Leaf(string? Value, int Flags) : Expr(Flags);
    public sealed record Op(int Code, Expr[] Kids, int Flags = 0) : Expr(Flags);

    public static Expr Id(string name) => new Leaf(name, 0x20);
    public static Expr Num(string value, bool auto = false) => new Leaf(value, auto ? 0x32 : 0x30);
    public static Expr Neg(string value, bool auto = false) => new Op(0x4B95, [Num(value)], auto ? 2 : 0);
    public static Expr Call(string f, Expr arg) => new Op(0xCE12, [Id(f), new Op(0x708E, [arg])]);
    public static readonly Expr Empty = new Leaf(null, 0);

    public sealed record Trace(int Line = 1, int Color = 0xFF0000, int? Symbol = null, int? Type = null, int? Weight = null, string? Label = null);

    public Expr[] Y = [Call("f", Id("x"))];
    public Expr[] Y2 = [];
    public Expr[] X = [Id("x")];
    public (Expr Lower, Expr Upper) YLimits = (Num("0", true), Num("1", true));
    public (Expr Lower, Expr Upper) XLimits = (Num("0", true), Num("10", true));
    public string Title = "", XLabel = "";
    public int XFlags = 0x4C, GridColor = 0x00FF00;
    public bool Legend;
    public Trace[] Traces = [new()];

    private readonly MemoryStream _out = new();
    private int _last;
    private const int NodeClass = 0x32;

    private void Bytes(params byte[] b) => _out.Write(b);
    private void Int(int v) => _out.Write(BitConverter.GetBytes(v));
    private void Number(int n) { if (n < 0x40) Bytes((byte)n); else Bytes((byte)(0x40 | n >> 8), (byte)n); }
    private void Text(string s) { Number(s.Length); _out.Write(Encoding.Unicode.GetBytes(s)); }
    private void Rgb(int c) => Bytes((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    private void Class(string name, int version) { Number(name.Length); _out.Write(Encoding.ASCII.GetBytes(name)); Int(version); Bytes(0, 0); Int(0x10); }

    private static Expr Pair(Expr a, Expr b) => new Op(0xC19F, [a, b]);
    private static Expr List(Expr[] items) => items.Length == 0 ? Empty : items.Aggregate((a, b) => new Op(0xC30A, [a, b]));
    private static Expr Axis((Expr Lower, Expr Upper) limits, Expr[] items) => Pair(Pair(Pair(limits.Upper, limits.Lower), Pair(Empty, Empty)), List(items));

    private void Node(Expr e, int parent, int id, bool last)
    {
        var flags = (byte)(e.Flags | (last ? 0x80 : 0x40));
        if (e is Leaf leaf)
        {
            Int(0x0F02);
            Bytes(flags);
            Number(parent);
            Bytes(0, 0);
            if (leaf.Value is { } v)
            {
                Number(v.Length + 1);
                if ((e.Flags & 0x10) != 0) Bytes(1);
                Text(v);
            }
            Bytes(0);
            return;
        }
        var op = (Op)e;
        Int(op.Code);
        Bytes(flags);
        Number(parent);
        if (op.Code is 0x4B95 or 0x708E or 0x700D) Bytes(0);
        for (var i = 0; i < op.Kids.Length; i++)
        {
            Number(++_last);
            Number(NodeClass);
            Node(op.Kids[i], id, _last, i == op.Kids.Length - 1);
        }
        if (op.Code is not (0x700D or 0xC119)) Bytes(0);
    }

    public byte[] Build()
    {
        Bytes(4); _out.Write("tree"u8); Int(0x1B); Bytes(0, 0); Int(NodeClass);
        _last = 5;
        Node(new Op(0x700D, [new Op(0xC119, [Pair(Axis(YLimits, Y), Axis((Num("0", true), Num("0", true)), Y2)), Axis(XLimits, X)])]), 0, 5, false);
        Number(_last + 1);
        Bytes(0, 2, 0, 0, 0);
        Class("d2_graph_format", 7);
        Class("graphData", 0);
        Bytes(0, 0, 0, 0, 2); Int(Legend ? 1 : 0); Int(3); Int(1); Int(40); Int(20); Bytes(1);
        Bytes(0, 1, 0, 0, 0);
        Class("axisFormat", 4);
        for (var i = 0; i < 3; i++)
        {
            if (i > 0) { Bytes(1); Number(0x1C); }
            Bytes((byte)(i == 0 ? XFlags : 0x4C)); Int(1); Int(1); Int(0); Text(i == 0 ? XLabel : ""); Rgb(GridColor); Rgb(0xFF0000);
        }
        Bytes(0); Text(Title); Bytes(1);
        Bytes(0, 1, 0, 0, 0);
        Class("trace2D", 3);
        Write(new Trace(Color: 0));
        Bytes(16);
        for (var i = 0; i < 16; i++) { Bytes((byte)i, 1); Number(0x1B); Write(i < Traces.Length ? Traces[i] : new Trace()); }
        return _out.ToArray();
    }

    private void Write(Trace t)
    {
        Bytes((byte)t.Line);
        Rgb(t.Color);
        Bytes((byte)((t.Symbol is null ? 1 : 0) | (t.Type is null ? 2 : 0) | (t.Weight is null ? 12 : 0) | (t.Label is null ? 16 : 0)));
        if (t.Symbol is { } s) Bytes((byte)s);
        if (t.Type is { } y) Bytes((byte)y);
        if (t.Weight is { } w) Bytes((byte)w, (byte)w);
        if (t.Label is { } l) Text(l);
        Bytes(1);
    }
}

public class PlotTests
{
    private static PlotInfo Read(PlotWriter w) => PlotReader.TryRead(w.Build()) ?? throw new InvalidOperationException("not read");
    private static List<string> Diff(PlotWriter a, PlotWriter b) => PlotDiff.Describe(Read(a), Read(b));

    [Fact]
    public void Reads_expressions_limits_and_settings()
    {
        var p = Read(new PlotWriter
        {
            Y = [PlotWriter.Call("f", PlotWriter.Id("x")), PlotWriter.Id("ydata")], Y2 = [PlotWriter.Id("g")],
            X = [PlotWriter.Id("x"), PlotWriter.Id("xdata")],
            YLimits = (PlotWriter.Neg("0.5", auto: true), PlotWriter.Num("2")),
            Title = "Résumé of a long title that needs a two-byte length because it is past 63 characters", XLabel = "time (s)", XFlags = 0x4F, Legend = true,
            Traces = [new(Label: "model"), new(Line: 0, Color: 0x0080C0, Symbol: 5, Type: 1, Weight: 3)],
        });
        Assert.Equal("f(x), ydata, g vs x, xdata", p.Summary);
        Assert.Equal((new PlotLimit("−0.5", true), new PlotLimit("2", false)), (p.Axes!["y"].Lower, p.Axes["y"].Upper));
        Assert.StartsWith("Résumé", p.Title);
        Assert.EndsWith("63 characters", p.Title);
        Assert.True(p.LegendShown);
        Assert.Equal(new PlotAxisFormat("time (s)", Log: true, GridLines: true), p.Formats["x"]);
        Assert.Equal(new PlotTrace("model", "red", "solid", "lines", "none", 1), p.Traces[0]);
        Assert.Equal(new PlotTrace("", "#0080c0", "none", "points", "circle", 3), p.Traces[1]);
    }

    [Fact]
    public void Says_which_traces_were_added_removed_or_edited()
    {
        var (f, g, h) = (PlotWriter.Id("f"), PlotWriter.Id("g"), PlotWriter.Id("h"));
        Assert.Equal(["added trace g"], Diff(new() { Y = [f] }, new() { Y = [f, g] }));
        Assert.Equal(["removed trace f"], Diff(new() { Y = [f, g] }, new() { Y = [g] }));
        Assert.Equal(["trace g → h", "x-axis x → t"], Diff(new() { Y = [f, g] }, new() { Y = [f, h], X = [PlotWriter.Id("t")] }));
    }

    [Fact]
    public void Tells_typed_limits_from_ranges_Mathcad_computed()
    {
        var auto1 = new PlotWriter { YLimits = (PlotWriter.Neg("0.087", true), PlotWriter.Num("0.087", true)) };
        var auto2 = new PlotWriter { YLimits = (PlotWriter.Neg("0.436", true), PlotWriter.Num("0.436", true)) };
        var typed = new PlotWriter { YLimits = (PlotWriter.Neg("1"), PlotWriter.Num("0.436", true)) };
        var first = Read(auto1);
        var second = Read(auto2);
        Assert.Equal(["y range −0.087..0.087 → −0.436..0.436 (automatic)"], PlotDiff.Describe(first, second));
        Assert.Equal(["y limits auto..auto → −1..auto"], PlotDiff.Describe(second, Read(typed)));
    }

    [Fact]
    public void Describes_title_axis_and_trace_formatting()
    {
        Assert.Equal(
            ["added title “Motor speed”", "x-axis label “t” → “time”", "x-axis now logarithmic", "x grid lines on", "legend shown",
             "f(x): red → blue, lines → bar, line solid → dash, symbol none → circle, weight 1 → 2, added legend text “model”"],
            Diff(new() { XLabel = "t" },
                 new() { XLabel = "time", Title = "Motor speed", XFlags = 0x4F, Legend = true, Traces = [new(3, 0x0000FF, 5, 3, 2, "model")] }));
    }

    [Fact]
    public void An_unknown_operator_costs_only_the_expressions()
    {
        var p = Read(new PlotWriter { Y = [new PlotWriter.Op(0xC7FF, [PlotWriter.Id("a"), PlotWriter.Id("b")])], Title = "Still read" });
        Assert.Null(p.Axes);
        Assert.Null(p.Summary);
        Assert.Equal("Still read", p.Title);
    }

    [Fact]
    public void Damaged_or_foreign_data_is_refused_without_throwing()
    {
        Assert.Null(PlotReader.TryRead(null));
        Assert.Null(PlotReader.TryRead([]));
        Assert.Null(PlotReader.TryRead(Encoding.UTF8.GetBytes("plot A")));
        var good = new PlotWriter { Title = "t" }.Build();
        for (var n = 0; n < good.Length - 80; n++) PlotReader.TryRead(good[..n]);
        for (var i = 0; i < good.Length; i++)
        {
            var bad = (byte[])good.Clone();
            bad[i] ^= 0xFF;
            PlotReader.TryRead(bad);
        }
    }

    [Fact]
    public void Every_plot_in_the_sheets_Mathcad_ships_is_read()
    {
        var folder = @"C:\Program Files (x86)\Mathcad\Mathcad 15\Resource Center\EN\qsheet";
        if (!Directory.Exists(folder)) return; // needs a local Mathcad 15 install
        var plots = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*.xmcd", SearchOption.AllDirectories))
        {
            var xml = WorksheetValidator.ReadWorksheetXml(File.ReadAllBytes(file), ".xmcd")!;
            if (!xml.Contains("schemas.mathsoft.com/worksheet30")) continue; // an older format the diff doesn't read
            foreach (var region in WorksheetDiff.ReadRegions(xml).Where(r => r.Kind == "plot"))
            {
                plots++;
                Assert.True(region.Graphic!.Plot?.Axes is not null, $"{file}, plot {region.Display}");
            }
        }
        Assert.True(plots > 100, $"{plots} plots");
    }
}
