using System.Text;
using System.Text.RegularExpressions;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

/// <summary>Writes a 3D plot item the way Mathcad does: settings in a small stream of an OLE compound file.</summary>
internal sealed class Plot3DWriter
{
    public int[] Types = [0];
    public string Title = "", XLabel = "";
    public int Width = 6350;
    public double Tilt = 0.6;
    public (double, double)? ZTyped;
    public (double, double) ZData = (-1, 1);
    public (double From, double To, int Points)? QuickPlot;
    public bool Unicode = true;

    public byte[] Settings()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        void Zeros(int n) => w.Write(new byte[n]);
        void Version() => w.Write(0x00090001);
        void Text(string s)
        {
            if (Unicode) w.Write([0xFF, 0xFE, 0xFF]);
            w.Write((byte)s.Length);
            w.Write((Unicode ? Encoding.Unicode : Encoding.Latin1).GetBytes(s));
        }
        void Range((double, double) r) { w.Write(r.Item1); w.Write(r.Item2); }

        Version(); w.Write(Width); w.Write(6350); Zeros(26);
        w.Write(Tilt); w.Write(6.0); w.Write(6.1); w.Write(400.0); w.Write(1.0);
        w.Write([1, 0]); Zeros(10); Text(Title); Zeros(15);
        Version(); w.Write((byte)1); Zeros(7);
        for (var i = 0; i < 3; i++)
        {
            var typed = i == 1 ? ZTyped : null;
            Version(); w.Write([1, 1, 0, 1, 1, (byte)(typed is null ? 1 : 0)]); Text(i == 2 ? XLabel : ""); Zeros(10); w.Write(i); Zeros(2);
            Range(typed ?? (-1, 1)); Range(i == 1 ? ZData : (0, 20)); Zeros(1);
        }
        for (var i = 0; i < 3; i++) { Version(); Zeros(64); }
        for (var i = 0; i < 7; i++) { w.Write((byte)(i < 3 ? 1 : 0)); if (i < 3) Zeros(28); }
        w.Write(Types.Length);
        foreach (var type in Types)
        {
            Version(); Zeros(30); w.Write((short)type); Zeros(2 + 12 + 24 + 12 + 2 + 10 + 12 + 6);
            w.Write(QuickPlot is not null);
            if (QuickPlot is { } q) { Range((q.From, q.To)); Range((q.From, q.To)); w.Write((short)q.Points); w.Write((short)q.Points); Zeros(2); }
            Text("");
        }
        return ms.ToArray();
    }

    public byte[] Build()
    {
        var stream = Settings();
        const int End = -2, Free = -1;
        var pieces = (stream.Length + 63) / 64;
        var dataSectors = (pieces * 64 + 511) / 512;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        // Sectors: 0 allocation table, 1 directory, 2 table of the small stream, 3... the small streams' container.
        w.Write([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);
        w.Write(new byte[16]);
        foreach (var v in new short[] { 0x3E, 3, -2, 9, 6 }) w.Write(v);
        w.Write(new byte[10]);
        foreach (var v in new[] { 1, 1, 0, 4096, 2, 1, End, 0, 0 }) w.Write(v);
        for (var i = 1; i < 109; i++) w.Write(Free);
        int[] table = [-3, End, End, .. Enumerable.Range(0, dataSectors).Select(i => i == dataSectors - 1 ? End : i + 4)];
        for (var i = 0; i < 128; i++) w.Write(i < table.Length ? table[i] : Free);
        Entry("Root Entry", 5, 3, pieces * 64);
        Entry("Contents", 2, 0, stream.Length);
        w.Write(new byte[256]);
        for (var i = 0; i < 128; i++) w.Write(i < pieces - 1 ? i + 1 : i == pieces - 1 ? End : Free);
        w.Write(stream);
        w.Write(new byte[dataSectors * 512 - stream.Length]);
        return [.. "CVSOleClientItem"u8, .. ms.ToArray()];

        void Entry(string name, byte type, int first, int length)
        {
            var e = new byte[128];
            Encoding.Unicode.GetBytes(name).CopyTo(e, 0);
            e[64] = (byte)(2 * name.Length + 2);
            e[66] = type;
            BitConverter.GetBytes(first).CopyTo(e, 116);
            BitConverter.GetBytes(length).CopyTo(e, 120);
            w.Write(e);
        }
    }
}

public class Plot3DTests
{
    private static Plot3DSettings Read(Plot3DWriter w) => Plot3DReader.TryRead(Plot3DReader.Contents(w.Build()))!;

    private static List<string> Changes(Plot3DWriter before, Plot3DWriter after, params string[] expressions) =>
        PlotDiff.Describe(new Plot3DInfo(expressions, Read(before)), new Plot3DInfo(expressions, Read(after)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // sheets from older versions store one byte per character
    public void Settings_are_read(bool unicode)
    {
        var s = Read(new Plot3DWriter { Types = [0, 2], Title = "Orbit", XLabel = "km", ZTyped = (0, 5), Unicode = unicode, QuickPlot = (-5, 5, 21) });
        Assert.Equal(("Orbit", true, "corner", false), (s.Title, s.Border, s.AxisStyle, s.Box));
        Assert.Equal(new Plot3DAxis("km", true, 0, 20, true), s.Axes["x"]);
        Assert.Equal(new Plot3DAxis("", false, 0, 5, true), s.Axes["z"]);
        Assert.Equal([new Plot3DItem("surface", "Rainbow", "−5..5 × −5..5, 20×20 grids"), new("data points", "Rainbow", "−5..5 × −5..5, 20×20 grids")], s.Items);
        Assert.Equal("F (surface), (X, Y, Z) (data points)", new Plot3DInfo(["F", "(X, Y, Z)"], s).Summary);
    }

    [Fact]
    public void Changes_are_described()
    {
        Assert.Empty(Changes(new(), new(), "F"));
        Assert.Equal(["z range −1..1 → 0..7.5 (automatic)"], Changes(new(), new() { ZData = (0, 7.5) }, "F"));
        Assert.Equal(["z limits 0..5 → 0..6"], Changes(new() { ZTyped = (0, 5) }, new() { ZTyped = (0, 6) }, "F"));
        Assert.Equal(["F: plotted over −5..5 × −5..5, 20×20 grids → 0..2 × 0..2, 40×40 grids"],
            Changes(new() { QuickPlot = (-5, 5, 21) }, new() { QuickPlot = (0, 2, 41) }, "F"));
        Assert.Equal(["added x-axis label “km”"], Changes(new(), new() { XLabel = "km" }, "F"));
        Assert.Empty(Changes(new() { Tilt = 0 }, new() { Tilt = 2 * Math.PI }, "F")); // the same view
    }

    [Fact]
    public void Damaged_items_never_throw()
    {
        var good = new Plot3DWriter { Title = "T", QuickPlot = (0, 1, 21) }.Build();
        var random = new Random(3);
        for (var i = 0; i < 4000; i++)
        {
            var bad = i % 2 == 0 ? good[..random.Next(good.Length)] : (byte[])good.Clone();
            for (var k = 0; k < 6 && bad.Length > 0; k++) bad[random.Next(bad.Length)] = (byte)random.Next(256);
            _ = Plot3DReader.TryRead(Plot3DReader.Contents(bad));
        }
        Assert.Null(Plot3DReader.TryRead(Plot3DReader.Contents("not a plot"u8.ToArray())));
    }

    [Fact]
    public void Every_3D_plot_in_the_sheets_Mathcad_ships_is_read()
    {
        const string Dir = @"C:\Program Files (x86)\Mathcad\Mathcad 15";
        if (!Directory.Exists(Dir)) return; // needs a local Mathcad 15 install
        var read = 0;
        foreach (var path in Directory.EnumerateFiles(Dir, "*.xmcd", SearchOption.AllDirectories))
        {
            var xml = WorksheetValidator.ReadWorksheetXml(File.ReadAllBytes(path), ".xmcd");
            if (xml is null || !Regex.IsMatch(xml, "<component [^>]*(013500e0|62e334b8)", RegexOptions.IgnoreCase) || !xml.Contains("schemas.mathsoft.com/worksheet30\"")) continue;
            foreach (var r in WorksheetDiff.ReadRegions(xml).Where(r => r.Kind == "3D plot"))
            {
                Assert.True(r.Graphic!.Plot3D!.Settings is not null, path);
                Assert.NotNull(r.Graphic.PlotSummary);
                Assert.DoesNotContain(r.Graphic.Plot3D.Settings.Items, i => i.Type.StartsWith('#') || i.Colormap.StartsWith('#'));
                read++;
            }
        }
        Assert.True(read > 0);
    }
}
