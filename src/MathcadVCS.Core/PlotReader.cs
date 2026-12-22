using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;

namespace MathcadVCS.Core;

/// <summary>One end of an axis: its value as text, and whether Mathcad computed it from the data or the user typed it.</summary>
public sealed record PlotLimit(string Text, bool Automatic);

/// <param name="Expressions">What is plotted on this axis, one entry per trace.</param>
/// <param name="Lower">Null when empty.</param>
/// <param name="Markers">Expressions of the axis's marker lines.</param>
public sealed record PlotAxis(IReadOnlyList<string> Expressions, PlotLimit? Lower, PlotLimit? Upper, IReadOnlyList<string> Markers);

public sealed record PlotAxisFormat(string Label, bool Log, bool GridLines);

/// <param name="Weight">Line and symbol weight; Mathcad's default is 1.</param>
public sealed record PlotTrace(string LegendLabel, string Color, string Line, string Type, string Symbol, int Weight);

/// <summary>What an X-Y or polar plot shows, read from Mathcad's binary plot item.</summary>
/// <param name="Axes">Expressions and limits by axis name ("y", "y2", "x"; "r" and "θ" for polar plots), or null if they
/// use an operator this reader doesn't know. The rest is then still available.</param>
/// <param name="Formats">Axis settings, by the same names.</param>
/// <param name="Traces">Trace settings in order (usually 16 slots, used or not).</param>
public sealed record PlotInfo(string Title, bool LegendShown, IReadOnlyDictionary<string, PlotAxis>? Axes,
    IReadOnlyDictionary<string, PlotAxisFormat> Formats, IReadOnlyList<PlotTrace> Traces)
{
    /// <summary>Every name used in the expressions, limits and markers; null if the expressions are unknown.</summary>
    public IReadOnlyCollection<string>? Names { get; init; }

    /// <summary>The plotted expressions in trace order: the y axis, then the second y axis.</summary>
    public IReadOnlyList<string> Plotted =>
        Axes is null ? [] : [.. new[] { "r", "y", "y2" }.Where(Axes.ContainsKey).SelectMany(a => Axes[a].Expressions)];

    public string XName => Formats.ContainsKey("θ") ? "θ" : "x";

    /// <summary>"f(x), g(x) vs x", or null if the expressions are unknown.</summary>
    public string? Summary =>
        Axes is null || Plotted.Count == 0 ? null
        : string.Join(", ", Plotted) + (Axes[XName].Expressions is { Count: > 0 } x ? $" vs {string.Join(", ", x)}" : "");
}

/// <summary>
/// Reads the undocumented binary item behind a Mathcad 14/15 2D plot. The layout was worked out from the 777 plots in the
/// sheets Mathcad ships and is described in docs/FINDINGS.md. It is a tree of numbered nodes holding the expressions and
/// limits, followed by the graph, axis and trace settings. Anything that doesn't fit the known layout makes the reader
/// give up (null) rather than guess, so callers must be ready to say only that the plot changed.
/// </summary>
public static class PlotReader
{
    public static PlotInfo? TryRead(byte[]? data)
    {
        if (data is null) return null;
        try { return Read(data); }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException) { return null; }
    }

    /// <summary>
    /// The part of the item that describes the plot. What comes before it is the region's id and place on the page, so
    /// the whole item changes when a plot is only moved.
    /// </summary>
    public static ReadOnlySpan<byte> Definition(byte[] data) =>
        data.AsSpan().IndexOf("\u0004tree"u8) is var at and >= 0 ? data.AsSpan(at) : data;

    private const int Root = 0x700D, Disabled = 0x4013, Graph = 0xC119, Pair = 0xC19F, List = 0xC30A, Parens = 0x708E,
        Apply = 0xCE12, Matrix = 0xC130, Postfix = 0xCC52, Derivative = 0xF924, Str = 0x0F5A;

    /// <summary>Operators that map straight to one in Mathcad's math XML, so <see cref="MathText"/> can show them.</summary>
    private static readonly Dictionary<int, string> Operators = new()
    {
        [0x4B95] = "neg", [0x7B9D] = "absval", [0x7B9A] = "sqrt", [0x8CB1] = "vectorize", [0x8CB3] = "transpose",
        [0xCA06] = "mult", [0xCC05] = "pow", [0xFC05] = "pow", [0xFB07] = "div", [0xC788] = "minus", [0xC789] = "plus",
        [0xC528] = "greaterThan", [0xC529] = "lessThan", [0xFD04] = "indexer", [0xFD34] = "matcol",
    };

    private sealed record Node(int Op, int Flags, string? Text)
    {
        public List<Node> Kids { get; } = [];
        public int Columns { get; set; } // of a matrix
        public bool Automatic => (Flags & 2) != 0;
        public bool IsLeaf => Op >> 8 == 0x0F;
        public bool IsEmpty => IsLeaf && string.IsNullOrEmpty(Text) && Op != Str;
    }

    private static readonly byte[] FormatHeader = [0, 2, 0, 0, 0, 15, .. "d2_graph_format"u8];

    private static PlotInfo? Read(byte[] data)
    {
        var at = data.AsSpan().IndexOf("\u0004tree"u8);
        if (at < 0) return null;
        var version = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 5));
        var r = new Cursor(data, at + 11, wide: version >= 0x1A);
        var nodeClass = r.Int32();

        // Everything after the expression tree is found by its class name too, so an unknown operator only costs the expressions.
        var formatAt = data.AsSpan(at).IndexOf(FormatHeader);
        if (formatAt < 0) return null;
        formatAt += at;

        Dictionary<string, PlotAxis>? axes = null;
        HashSet<string>? names = null;
        var isPolar = (bool?)null;
        try
        {
            var graph = new TreeReader(r, nodeClass).Read();
            if (r.Position + 1 == formatAt || r.Position + 2 == formatAt) // a one- or two-byte object number comes first
            {
                (axes, isPolar) = ReadAxes(graph);
                names = [.. Leaves(graph).Where(n => !n.IsEmpty && n.Op != Str && (n.Flags & 0x10) == 0).Select(n => n.Text!)];
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException) { }

        // Polar plots store two axes and X-Y plots three; without the expressions, try both.
        foreach (var polar in isPolar is { } known ? [known] : new[] { false, true })
        {
            try { return ReadFormat(new Cursor(data, formatAt + 5, r.Wide), polar, axes) with { Names = names }; }
            catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException) { }
        }
        return null;
    }

    // ---- Expressions and limits ----

    /// <summary>
    /// Nodes are numbered in order, and each names its parent, which makes misreading detectable. A node is: operator
    /// (int32), flags (0x80 last child, 0x20 has text, 0x10 the text is a number, 0x02 computed by Mathcad), parent number,
    /// children, trailer. Children are preceded by their number and the node class number.
    /// </summary>
    private sealed class TreeReader(Cursor r, int nodeClass)
    {
        private int _last;
        private int _depth;

        public Node Read()
        {
            var node = ReadNode(0, -1);
            while (node.Op is Root or Disabled) node = node.Kids[0];
            return node.Op == Graph ? node : throw new InvalidDataException("Not a 2D graph.");
        }

        private Node ReadNode(int parent, int id)
        {
            if (++_depth > 400) throw new InvalidDataException("Too deep.");
            var op = r.Int32();
            var flags = r.Byte();
            if (r.Number() != parent) throw new InvalidDataException("Unexpected parent.");
            Node node;
            if (op >> 8 == 0x0F)
            {
                node = ReadLeaf(op, flags);
                _depth--;
                return node;
            }
            if (op is not (Root or Disabled or Graph or Pair or List or Parens or Apply or Matrix or Postfix or Derivative) &&
                !Operators.ContainsKey(op)) throw new InvalidDataException($"Unknown operator {op:X}.");
            node = new Node(op, flags, null);
            if (op is Root or Disabled or Parens or 0x4B95 or 0x7B9A or 0x7B9D) r.Expect(0);
            while (true)
            {
                var childId = r.Number();
                if (childId == 0) break; // a second operand that isn't there
                if (r.Number() != nodeClass || (_last != 0 && childId != _last + 1)) throw new InvalidDataException("Unexpected node number.");
                _last = childId;
                if (id < 0) id = childId - 1; // the root isn't numbered itself
                var childFlags = r.Peek(4);
                node.Kids.Add(ReadNode(id, childId));
                if (op is Root or Disabled) return node;           // nothing after the graph belongs to the tree
                if (op == Graph && node.Kids.Count == 2) return node; // its trailer is the format
                if ((childFlags & 0x80) != 0) break;
            }
            if (op == Matrix)
            {
                r.Skip(4);
                r.Number(); // rows
                node.Columns = r.Number();
            }
            else if (op == 0x7B9D) r.Skip(4);
            r.Byte();
            _depth--;
            return node;
        }

        private Node ReadLeaf(int op, int flags)
        {
            r.Expect(0);
            r.Expect(0);
            string? text = null;
            if ((flags & 0x20) != 0)
            {
                r.Number(); // size of what follows
                if ((flags & 0x10) != 0) r.Byte();
                text = r.Text();
            }
            else if ((flags & 0x10) != 0) r.Byte();
            r.Byte();
            return new Node(op, flags, text == "_n_u_l_l_" ? null : text);
        }
    }

    private static (Dictionary<string, PlotAxis>, bool IsPolar) ReadAxes(Node graph)
    {
        var (vertical, horizontal) = (graph.Kids[0], graph.Kids[1]);
        var axes = new Dictionary<string, PlotAxis>();
        // X-Y: (first y axis, second y axis). Polar: one axis, whose second part is an expression.
        var polar = vertical.Kids[1].Op != Pair;
        if (polar) axes["r"] = ReadAxis(vertical);
        else
        {
            axes["y"] = ReadAxis(vertical.Kids[0]);
            axes["y2"] = ReadAxis(vertical.Kids[1]);
        }
        axes[polar ? "θ" : "x"] = ReadAxis(horizontal);
        return (axes, polar);
    }

    /// <summary>(((upper, lower), (marker, marker)), expressions)</summary>
    private static PlotAxis ReadAxis(Node axis)
    {
        if (axis.Op != Pair || axis.Kids[0].Op != Pair || axis.Kids[0].Kids[0].Op != Pair || axis.Kids[0].Kids[1].Op != Pair)
            throw new InvalidDataException("Unexpected axis.");
        var limits = axis.Kids[0].Kids[0].Kids;
        var markers = axis.Kids[0].Kids[1].Kids;
        return new PlotAxis([.. Flatten(axis.Kids[1], List).Where(n => !n.IsEmpty).Select(Show)], Limit(limits[1]), Limit(limits[0]),
            [.. markers.Where(n => !n.IsEmpty).Select(Show)]);

        static PlotLimit? Limit(Node n) => n.IsEmpty ? null : new PlotLimit(Show(n), n.Automatic);
    }

    private static string Show(Node n) => MathText.Render(ToXml(n));

    private static IEnumerable<Node> Flatten(Node n, int op) => n.Op == op ? n.Kids.SelectMany(k => Flatten(k, op)) : [n];

    private static IEnumerable<Node> Leaves(Node n) => n.IsLeaf ? [n] : n.Kids.SelectMany(Leaves);

    /// <summary>The node as Mathcad's math XML, so plots read the same as equations.</summary>
    private static XElement ToXml(Node n)
    {
        if (n.IsLeaf)
            return n.Op == Str ? E("str", n.Text ?? "") : n.IsEmpty ? E("placeholder") : E((n.Flags & 0x10) != 0 ? "real" : "id", n.Text!);
        switch (n.Op)
        {
            case Parens when n.Kids[0].Op == Matrix: return ToXml(n.Kids[0]); // shown in brackets already
            case Parens: return E("parens", ToXml(n.Kids[0]));
            case List: return E("sequence", Flatten(n, List).Select(ToXml));
            case Apply when n.Kids[1].Op == Parens:
                return E("apply", ToXml(n.Kids[0]), Flatten(n.Kids[1].Kids[0], List).Select(ToXml));
            case Postfix: return E("unitedValue", n.Kids.Select(ToXml));
            case Matrix: // elements are stored last to first
                var elements = Flatten(n, Matrix).Where(k => !k.IsEmpty).Select(ToXml).Reverse().ToList();
                return n.Columns == 1
                    ? E("matrix", new XAttribute("rows", elements.Count), new XAttribute("cols", 1), elements)
                    : E("matrix", elements);
            case Derivative:
                return E("apply", E("derivative"), E("lambda", E("boundVars", ToXml(n.Kids[0])), ToXml(n.Kids[1])));
        }
        return Operators.TryGetValue(n.Op, out var name)
            ? E("apply", E(name), n.Kids.SelectMany((k, i) => name == "indexer" && i == 1 ? Flatten(k, List) : [k]).Select(ToXml))
            : throw new InvalidDataException($"Unexpected {n.Op:X} in an expression.");

        static XElement E(string name, params object[] content) => new(MathText.Ml + name, content);
    }

    // ---- Settings ----

    private static readonly string[] Lines = ["none", "solid", "dot", "dash", "dadot"];
    private static readonly string[] Types = ["lines", "points", "error", "bar", "step", "draw", "stem", "solid bar"];
    private static readonly string[] Symbols = ["none", "x", "+", "box", "diamond", "circle", "triangle", "solid box", "solid diamond",
        "solid circle", "solid triangle"];
    /// <summary>Older files number the colors instead of storing them.</summary>
    private static readonly int[] OldColors = [0xFF0000, 0x0000FF, 0x00FF00, 0xFF00FF, 0x00FFFF, 0x804000, 0x000000];

    private static PlotInfo ReadFormat(Cursor r, bool polar, Dictionary<string, PlotAxis>? axes)
    {
        r.ClassHeader("d2_graph_format");
        r.ClassHeader("graphData");
        r.Skip(5);
        var legend = (r.Int32() & 1) != 0;
        r.Skip(16); // grid and axes style, size
        r.Skip(6);

        r.ClassHeader("axisFormat");
        var formats = new Dictionary<string, PlotAxisFormat>();
        var names = polar ? new[] { "r", "θ" } : ["x", "y", "y2"];
        for (var i = 0; i < names.Length; i++)
        {
            if (i > 0) { r.Byte(); r.Number(); }
            var flags = r.Byte();
            r.Skip(12);
            formats[names[i]] = new PlotAxisFormat(r.Text().Trim(), (flags & 1) != 0, (flags & 2) != 0);
            r.Skip(6); // grid and marker colors
        }
        if (!polar) r.Byte();
        var title = r.Text().Trim();
        r.Skip(6);

        var version = r.ClassHeader("trace2D");
        ReadTrace(r, version); // the default trace, then the count
        var count = r.Byte();
        var traces = new List<PlotTrace>();
        for (var i = 0; i < count; i++)
        {
            r.Skip(2);
            r.Number();
            traces.Add(ReadTrace(r, version));
        }
        return new PlotInfo(title, legend, axes, formats, traces);
    }

    /// <summary>Settings at their default are left out, each marked by a bit.</summary>
    private static PlotTrace ReadTrace(Cursor r, int version)
    {
        var line = r.Byte();
        int color;
        if (version >= 2) color = (r.Byte() << 16) | (r.Byte() << 8) | r.Byte();
        else color = OldColors[r.Byte()];
        var defaults = r.Byte();
        int Setting(int bit, int byDefault) => (defaults & bit) != 0 ? byDefault : r.Byte();
        var symbol = Setting(1, 0);
        var type = Setting(2, 0);
        var weight = Setting(4, 1);
        Setting(8, 1); // symbol weight; always the same as the line's in every file seen
        var label = (defaults & 16) != 0 ? "" : r.Text().Trim();
        if (version >= 2) r.Byte(); // symbol frequency
        return new PlotTrace(label, ColorName(color), Name(Lines, line), Name(Types, type), Name(Symbols, symbol), weight);

        static string Name(string[] names, int i) => i < names.Length ? names[i] : $"#{i}";
    }

    private static string ColorName(int rgb) => rgb switch
    {
        0xFF0000 => "red", 0x0000FF => "blue", 0x00FF00 => "green", 0xFF00FF => "magenta", 0x00FFFF => "cyan", 0x804000 => "brown",
        0x000000 => "black", 0xFFFFFF => "white", _ => $"#{rgb:x6}",
    };

    private sealed class Cursor(byte[] data, int position, bool wide)
    {
        public int Position { get; private set; } = position;
        public bool Wide => wide;

        public byte Byte() => data[Position++];
        public byte Peek(int ahead) => data[Position + ahead];
        public void Skip(int n) => Position += n;

        public void Expect(byte value)
        {
            if (Byte() != value) throw new InvalidDataException("Unexpected byte.");
        }

        public int Int32()
        {
            var v = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(Position));
            Position += 4;
            return v;
        }

        /// <summary>A count or object number: one byte up to 0x3F, two from 0x40 (marked by the top bits 01).</summary>
        public int Number()
        {
            var b = Byte();
            return b < 0x40 ? b : b < 0x80 ? ((b & 0x3F) << 8) | Byte() : throw new InvalidDataException("Number too large.");
        }

        /// <summary>Length, then characters: UTF-16 in current files, one byte each in older ones and for Mathcad's own markers.</summary>
        public string Text()
        {
            var n = Number();
            var narrow = !wide || (n == 9 && data.AsSpan(Position, 9).SequenceEqual("_n_u_l_l_"u8));
            var bytes = data.AsSpan(Position, narrow ? n : n * 2);
            Position += bytes.Length;
            return (narrow ? Encoding.Latin1 : Encoding.Unicode).GetString(bytes);
        }

        /// <summary>Class name, version (returned), two bytes, object number.</summary>
        public int ClassHeader(string name)
        {
            var n = Number();
            if (n != name.Length || !data.AsSpan(Position, n).SequenceEqual(Encoding.ASCII.GetBytes(name)))
                throw new InvalidDataException($"Expected {name}.");
            Position += n;
            var version = Int32();
            Skip(6);
            return version;
        }
    }
}
