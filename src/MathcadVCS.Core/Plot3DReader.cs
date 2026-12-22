using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MathcadVCS.Core;

/// <param name="Lower">Typed, or taken from the data if <paramref name="Automatic"/>.</param>
/// <param name="Numbers">Tick marks and numbers are shown.</param>
public sealed record Plot3DAxis(string Label, bool Automatic, double Lower, double Upper, bool Numbers);

/// <param name="Type">"surface", "contour", "data points", "vector field", "bar" or "patch".</param>
/// <param name="QuickPlot">For a plotted function, the ranges and grid it is evaluated on; otherwise null.</param>
public sealed record Plot3DItem(string Type, string Colormap, string? QuickPlot);

/// <param name="Rotation">The three view angles in radians.</param>
/// <param name="AxisStyle">"perimeter", "corner" or "none".</param>
/// <param name="Axes">By name: "x", "y", "z".</param>
/// <param name="Items">One for each plotted expression.</param>
public sealed record Plot3DSettings(string Title, bool Border, bool EqualScales, string AxisStyle, bool Box, IReadOnlyList<double> Rotation,
    double Zoom, IReadOnlyDictionary<string, Plot3DAxis> Axes, IReadOnlyList<Plot3DItem> Items);

/// <summary>What a 3D plot shows.</summary>
/// <param name="Expressions">What is plotted, from the worksheet's XML.</param>
/// <param name="Settings">Null if the plot's binary item can't be read.</param>
public sealed record Plot3DInfo(IReadOnlyList<string> Expressions, Plot3DSettings? Settings)
{
    /// <summary>"surface plot of M", or "F (surface), (X, Y, Z) (data points)"; null if nothing is plotted.</summary>
    public string? Summary
    {
        get
        {
            if (Expressions.Count == 0) return null;
            var types = Settings?.Items.Select(i => i.Type).ToList() ?? [];
            if (types.Distinct().Count() == 1) return $"{types[0]} plot of {string.Join(", ", Expressions)}";
            return string.Join(", ", types.Count == Expressions.Count ? Expressions.Zip(types, (e, t) => $"{e} ({t})") : Expressions);
        }
    }
}

/// <summary>
/// Reads the settings of a Mathcad 14/15 3D plot. They are in the "Contents" stream of the OLE storage inside the plot's
/// binary item; the layout was worked out from the 232 plots in the sheets Mathcad ships and is described in
/// docs/FINDINGS.md. As with <see cref="PlotReader"/>, anything that doesn't fit makes the reader give up (null).
/// </summary>
public static class Plot3DReader
{
    /// <summary>The component classes that are 3D plots: Mathcad 15's, and one found in sheets from older versions.</summary>
    private static readonly string[] Classes = ["013500e0-1122-11db-9380-000d56c6051a", "62e334b8-fdda-4b2b-9bb4-48def95f2af1"];

    public static bool IsPlotClass(string? clsid) => clsid is not null && Classes.Contains(clsid.Trim('{', '}').ToLowerInvariant());

    /// <summary>The settings stream inside a component's binary item, or null.</summary>
    public static byte[]? Contents(byte[]? item)
    {
        if (item is null) return null;
        try { return OleStream(item, "Contents"); }
        catch (Exception ex) when (IsBadData(ex)) { return null; }
    }

    public static Plot3DSettings? TryRead(byte[]? contents)
    {
        if (contents is null) return null;
        try { return Read(new Cursor(contents)); }
        catch (Exception ex) when (IsBadData(ex)) { return null; }
    }

    private static bool IsBadData(Exception ex) => ex is InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException;

    private static readonly string[] Types = ["surface", "contour", "data points", "vector field", "bar", "patch"];
    private static readonly string[] AxisStyles = ["perimeter", "corner", "none"];
    /// <summary>Two built in, then Mathcad's cmaps folder in alphabetical order.</summary>
    private static readonly string[] Colormaps = ["Rainbow", "Grayscale", "Blues", "Fire", "Gamma", "Greens", "Neon", "Reds", "Royal", "Topograf"];

    private static Plot3DSettings Read(Cursor r)
    {
        r.Version();
        r.Skip(8);  // size, which the region has too
        r.Skip(26); // the same in every file
        var rotation = new[] { r.Double(), r.Double(), r.Double() };
        r.Skip(8);  // viewing distance; depends on the data
        var zoom = r.Double();
        var (border, equalScales) = (r.Byte() != 0, r.Byte() != 0);
        r.Skip(1 + 4 + 4 + 1); // unknown, two colors, unknown
        var title = r.Text().Trim();
        r.Skip(15);
        r.Version();
        var axisStyle = Name(AxisStyles, r.Byte());
        r.Skip(5);
        var box = r.Byte() != 0;
        r.Skip(1);

        var axes = new Dictionary<string, Plot3DAxis>();
        for (var i = 0; i < 3; i++)
        {
            axes[new[] { "y", "z", "x" }[i]] = ReadAxis(r, i);
        }
        for (var i = 0; i < 3; i++) // the three back planes and their grids
        {
            r.Version();
            r.Skip(64);
        }
        for (var i = 0; i < 7; i++) // lights
        {
            if (r.Byte() != 0) r.Skip(28);
        }
        var count = r.Int32();
        if (count is < 0 or > 100) throw new InvalidDataException("Unlikely number of plots.");
        var items = new List<Plot3DItem>();
        for (var i = 0; i < count; i++) items.Add(ReadItem(r));
        if (!r.AtEnd) throw new InvalidDataException("Unexpected data after the last plot.");
        return new Plot3DSettings(title, border, equalScales, axisStyle, box, rotation, zoom, axes, items);
    }

    private static Plot3DAxis ReadAxis(Cursor r, int index)
    {
        r.Version();
        var numbers = r.Byte() != 0;
        r.Skip(4);
        var automatic = r.Byte() != 0;
        var label = r.Text().Trim();
        r.Skip(10); // number of grid lines, weights
        if (r.Int32() != index) throw new InvalidDataException("Unexpected axis number.");
        r.Skip(2);
        var typed = (r.Double(), r.Double());
        var fromData = (r.Double(), r.Double());
        r.Skip(1);
        var (lower, upper) = automatic ? fromData : typed;
        return new Plot3DAxis(label, automatic, lower, upper, numbers);
    }

    private static Plot3DItem ReadItem(Cursor r)
    {
        r.Version();
        r.Skip(30); // colors, scales
        var type = Name(Types, r.UInt16());
        r.Skip(2 + 4 + 4 + 4); // version, drawing flags, more flags, point size
        r.Skip(24);            // extent of the data
        r.Skip(12);
        var map = r.UInt16();
        r.Skip(10 + 12 + 6);
        string? quickPlot = null;
        if (r.Byte() != 0)
        {
            var (a, b, c, d) = (r.Double(), r.Double(), r.Double(), r.Double());
            // Stored as the number of points; Mathcad's dialog asks for the number of grids, one less.
            quickPlot = $"{Number(a)}..{Number(b)} × {Number(c)}..{Number(d)}, {r.UInt16() - 1}×{r.UInt16() - 1} grids";
            r.Skip(2);
        }
        var mapName = r.Text();
        return new Plot3DItem(type, mapName.Length > 0 ? mapName : Name(Colormaps, map), quickPlot);
    }

    private static string Name(string[] names, int i) => i < names.Length ? names[i] : $"#{i}";

    internal static string Number(double v) => v.ToString("G4", CultureInfo.InvariantCulture).Replace('-', '−');

    private sealed class Cursor(byte[] data)
    {
        private int _at;

        public bool AtEnd => _at == data.Length;

        public byte Byte() => data[_at++];
        public int UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public double Double() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));

        public void Skip(int n) => Take(n);

        /// <summary>Each part starts with the version numbers 1 and 9.</summary>
        public void Version()
        {
            if (Int32() != 0x00090001) throw new InvalidDataException("Unexpected version.");
        }

        /// <summary>An MFC string: length, then one byte per character, or FF FE FF, length and UTF-16.</summary>
        public string Text()
        {
            int n = Byte();
            var wide = n == 0xFF && data[_at] == 0xFE && data[_at + 1] == 0xFF;
            if (wide)
            {
                _at += 2;
                n = Byte();
            }
            if (n == 0xFF) n = UInt16();
            return (wide ? Encoding.Unicode : Encoding.Latin1).GetString(Take(wide ? 2 * n : n));
        }

        private ReadOnlySpan<byte> Take(int n)
        {
            var s = data.AsSpan(_at, n);
            _at += n;
            return s;
        }
    }

    // ---- OLE compound file, just enough to get one small stream ----

    private static byte[]? OleStream(byte[] item, string name)
    {
        var start = item.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);
        if (start < 0) return null;
        var file = item.AsMemory(start);
        int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(file.Span[at..]);
        var (shift, miniShift) = (BinaryPrimitives.ReadUInt16LittleEndian(file.Span[30..]), BinaryPrimitives.ReadUInt16LittleEndian(file.Span[32..]));
        if (shift is not (9 or 12) || miniShift != 6) throw new InvalidDataException("Unexpected sector size.");
        var size = 1 << shift;
        var maxSectors = file.Length / size + 1;

        // Up to 109 allocation table sectors are listed in the header; larger files (over 6 MB) aren't handled.
        var table = new List<int>();
        for (var i = 0; i < Math.Min(Int(44), 109); i++)
        {
            var sector = file.Slice(checked((Int(76 + 4 * i) + 1) * size), size);
            for (var k = 0; k < size; k += 4) table.Add(BinaryPrimitives.ReadInt32LittleEndian(sector.Span[k..]));
        }
        byte[] Chain(int first)
        {
            using var ms = new MemoryStream();
            var steps = 0;
            for (var s = first; s >= 0; s = table[s])
            {
                if (++steps > maxSectors) throw new InvalidDataException("Endless chain.");
                ms.Write(file.Span.Slice(checked((s + 1) * size), size));
            }
            return ms.ToArray();
        }

        var directory = Chain(Int(48));
        byte[]? mini = null;
        for (var at = 0; at + 128 <= directory.Length; at += 128)
        {
            var entry = directory.AsSpan(at, 128);
            var nameBytes = BinaryPrimitives.ReadUInt16LittleEndian(entry[64..]);
            var (type, first, length) = (entry[66], BinaryPrimitives.ReadInt32LittleEndian(entry[116..]), BinaryPrimitives.ReadInt32LittleEndian(entry[120..]));
            if (type == 5) mini = Chain(first); // the root entry holds the small streams, in 64-byte pieces
            if (type != 2 || nameBytes < 2 || Encoding.Unicode.GetString(entry[..(nameBytes - 2)]) != name) continue;
            if (length >= Int(56)) return Chain(first)[..length];
            var miniTable = Chain(Int(60));
            using var ms = new MemoryStream();
            for (var s = first; s >= 0 && ms.Length < length; s = BinaryPrimitives.ReadInt32LittleEndian(miniTable.AsSpan(checked(4 * s))))
                ms.Write(mini.AsSpan(checked(64 * s), 64));
            return ms.ToArray()[..length];
        }
        return null;
    }
}
