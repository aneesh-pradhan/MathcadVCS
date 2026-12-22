using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class GraphicDiffTests
{
    private const string Ml = "http://schemas.mathsoft.com/math30";

    /// <summary>Enough of a PNG for its header to give a size.</summary>
    private static byte[] Png(int w, int h, byte tag = 0) =>
    [
        0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
        (byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w, (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h, 8, 6, 0, 0, 0, tag,
    ];

    private static string Gzip(byte[] data, DateTime? stamp = null)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(data);
        var bytes = ms.ToArray();
        // The gzip header's mtime field (bytes 4–7): Mathcad's own writer fills it, so the same plot can differ here.
        var t = (int)((stamp ?? DateTime.UnixEpoch).Subtract(DateTime.UnixEpoch).TotalSeconds);
        BitConverter.GetBytes(t).CopyTo(bytes, 4);
        return Convert.ToBase64String(bytes);
    }

    private sealed class SheetBuilder
    {
        private readonly List<string> _regions = [];
        private readonly List<string> _items = [];
        private int _nextItem;
        private int _nextRegion;

        public SheetBuilder(int firstItemId = 1) => _nextItem = firstItemId;

        private int Item(string base64, bool gzip = false)
        {
            var id = _nextItem++;
            _items.Add($"<item item-id=\"{id}\"{(gzip ? " content-encoding=\"gzip\"" : "")}>{base64}</item>");
            return id;
        }

        public SheetBuilder Eq(double top, string name, string value)
        {
            _regions.Add($"<region region-id=\"{++_nextRegion}\" left=\"10\" top=\"{top}\" width=\"40\" height=\"12\"><math>" +
                         $"<ml:define><ml:id xml:space=\"preserve\">{name}</ml:id><ml:real>{value}</ml:real></ml:define></math></region>");
            return this;
        }

        /// <summary>An equation with the picture Mathcad stores of it.</summary>
        public SheetBuilder DrawnEq(double top, string name, string value, byte look)
        {
            var rendering = Item(Convert.ToBase64String(Png(40, 16, look)));
            Eq(top, name, value);
            _regions[^1] = _regions[^1].Replace("</math>", $"</math><rendering item-idref=\"{rendering}\"/>");
            return this;
        }

        public SheetBuilder Math(double top, string ml)
        {
            _regions.Add($"<region region-id=\"{++_nextRegion}\" left=\"10\" top=\"{top}\" width=\"40\" height=\"12\"><math>{ml}</math></region>");
            return this;
        }

        /// <summary>An embedded table or control that sets a variable.</summary>
        public SheetBuilder Component(double top, string output, string data)
        {
            var item = Item(Convert.ToBase64String(Encoding.UTF8.GetBytes(data)));
            _regions.Add($"<region region-id=\"{++_nextRegion}\" left=\"10\" top=\"{top}\" width=\"90\" height=\"20\"><component item-idref=\"{item}\">" +
                         $"<inputs/><outputs><ml:id xml:space=\"preserve\">{output}</ml:id></outputs></component></region>");
            return this;
        }

        public SheetBuilder Plot(double top, string definition, DateTime? gzipStamp = null, double width = 200, double height = 150, byte look = 1) =>
            Plot(top, Encoding.UTF8.GetBytes(definition), gzipStamp, width, height, look);

        public SheetBuilder Plot(double top, byte[] definition, DateTime? gzipStamp = null, double width = 200, double height = 150, byte look = 1, int? pixelWidth = null)
        {
            var plot = Item(Gzip(definition, gzipStamp), gzip: true);
            var rendering = Item(Convert.ToBase64String(Png(pixelWidth ?? (int)System.Math.Round(width * 4 / 3), 200, look)));
            _regions.Add($"<region region-id=\"{++_nextRegion}\" left=\"10\" top=\"{top}\" width=\"{width}\" height=\"{height}\">" +
                         $"<plot disable-calc=\"false\" item-idref=\"{plot}\"/><rendering item-idref=\"{rendering}\"/></region>");
            return this;
        }

        public SheetBuilder Plot3D(double top, string inputs, byte[] item, byte look = 1)
        {
            var plot = Item(Gzip(item), gzip: true);
            var rendering = Item(Convert.ToBase64String(Png(267, 200, look)));
            _regions.Add($"<region region-id=\"{++_nextRegion}\" left=\"10\" top=\"{top}\" width=\"200\" height=\"150\">" +
                         $"<component clsid-buddy=\"013500E0-1122-11DB-9380-000D56C6051A\" item-idref=\"{plot}\"><inputs>{inputs}</inputs><outputs/></component>" +
                         $"<rendering item-idref=\"{rendering}\"/></region>");
            return this;
        }

        public SheetBuilder Picture(double top, int pw, int ph, byte tag = 0, double width = 100, double height = 80)
        {
            var png = Item(Convert.ToBase64String(Png(pw, ph, tag)));
            var rendering = Item(Convert.ToBase64String(Png(pw, ph, tag)));
            _regions.Add($"<region region-id=\"{++_nextRegion}\" left=\"10\" top=\"{top}\" width=\"{width}\" height=\"{height}\">" +
                         $"<picture><png item-idref=\"{png}\" display-width=\"{width}\" display-height=\"{height}\"/></picture>" +
                         $"<rendering item-idref=\"{rendering}\"/></region>");
            return this;
        }

        public string Build() =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<worksheet version=\"3.0.3\" xmlns=\"http://schemas.mathsoft.com/worksheet30\" " +
            $"xmlns:ml=\"{Ml}\"><regions>{string.Concat(_regions)}</regions><binaryContent>{string.Concat(_items)}</binaryContent></worksheet>";
    }

    [Fact]
    public void Renumbered_items_and_regzipped_plots_are_not_changes()
    {
        var older = new SheetBuilder(1).Eq(10, "a", "1").Plot(40, "plot A", DateTime.UnixEpoch.AddDays(1)).Picture(300, 64, 48).Build();
        var newer = new SheetBuilder(50).Eq(10, "a", "1").Plot(40, "plot A", DateTime.UnixEpoch.AddDays(9)).Picture(300, 64, 48).Build();
        var diff = WorksheetDiff.Compare(older, newer);
        Assert.Empty(diff.Items);
        Assert.Equal(3, diff.Unchanged);
    }

    [Fact]
    public void A_changed_plot_is_reported_where_it_is_with_both_pictures()
    {
        var older = new SheetBuilder().Eq(10, "a", "1").Plot(40, "plot A", look: 1).Build();
        var newer = new SheetBuilder().Eq(10, "a", "1").Plot(40, "plot A, trace 2 added", look: 2).Build();
        var diff = WorksheetDiff.Compare(older, newer);
        Assert.Equal(["~ [plot] below “a := 1”: the plot changed (data, traces, axes or formatting)"], diff.Lines());
        var change = Assert.Single(diff.GraphicChanges());
        Assert.Equal((267, 200), WorksheetDiff.ImageSize(change.Before!.Graphic!.Image));
        Assert.NotNull(change.After!.Graphic!.Image);
        Assert.NotEqual(change.Before.Graphic.Image, change.After.Graphic.Image);
    }

    [Fact]
    public void A_readable_plot_says_what_changed()
    {
        byte[] Definition(int gridColor, params string[] traces) =>
            new PlotWriter { Y = [.. traces.Select(PlotWriter.Id)], GridColor = gridColor }.Build();
        string Sheet(byte[] plot, double width = 200) => new SheetBuilder().Eq(10, "a", "1").Plot(40, plot, width: width).Build();

        var older = Sheet(Definition(0xFF00, "f"));
        Assert.Equal(["~ [plot] below “a := 1”: added trace g; resized 200×150 → 300×150 pt"],
            WorksheetDiff.Compare(older, Sheet(Definition(0xFF00, "f", "g"), 300)).Lines());
        // Something this reader doesn't itemize is still reported.
        Assert.Equal(["~ [plot] below “a := 1”: other plot settings changed"], WorksheetDiff.Compare(older, Sheet(Definition(0, "f"))).Lines());
        Assert.Equal(["+ [plot] below “a := 1”: f vs x"], WorksheetDiff.Compare(new SheetBuilder().Eq(10, "a", "1").Build(), older).Lines());
    }

    /// <summary>a and b are numbers, k := a, f(x) := k·x, g(b) := b; then a plot with a fixed definition.</summary>
    private static string DependentSheet(string a, string b, byte look, byte[] plot, double plotTop = 90)
    {
        static string Id(string n) => $"<ml:id xml:space=\"preserve\">{n}</ml:id>";
        static string Function(string f, string x, string body) =>
            $"<ml:define><ml:function>{Id(f)}<ml:boundVars>{Id(x)}</ml:boundVars></ml:function>{body}</ml:define>";
        return new SheetBuilder().Eq(10, "a", a).Eq(20, "b", b).Math(30, $"<ml:define>{Id("k")}{Id("a")}</ml:define>")
            .Math(40, Function("f", "x", $"<ml:apply><ml:mult/>{Id("k")}{Id("x")}</ml:apply>")).Math(50, Function("g", "b", Id("b")))
            .Plot(plotTop, plot, look: look).Build();
    }

    private static byte[] PlotOf(string f) => new PlotWriter
    {
        Y = [PlotWriter.Call(f, PlotWriter.Id("x"))], YLimits = (PlotWriter.Num("0"), PlotWriter.Num("5")), XLimits = (PlotWriter.Num("0"), PlotWriter.Num("5")),
    }.Build();

    [Fact]
    public void A_plot_whose_data_changed_is_listed_even_if_its_definition_did_not()
    {
        var older = DependentSheet("1", "1", 1, PlotOf("f"));
        // a reaches the plot through k and f.
        var diff = WorksheetDiff.Compare(older, DependentSheet("2", "1", 2, PlotOf("f")));
        Assert.Equal(["~ a := 1   →   a := 2", "~ [plot] below “g(b) := b”: the plotted data changed"], diff.Lines());
        Assert.Single(diff.GraphicChanges());
        Assert.Equal(4, diff.Unchanged);
        // Moved as well: listed once, as changed.
        Assert.Equal(2, WorksheetDiff.Compare(older, DependentSheet("2", "1", 2, PlotOf("f"), plotTop: 200)).Items.Count);
        // Its expressions can't be read: any changed definition may be the cause.
        var unreadable = "plot A"u8.ToArray();
        Assert.Equal(2, WorksheetDiff.Compare(DependentSheet("1", "1", 1, unreadable), DependentSheet("2", "1", 2, unreadable)).Items.Count);
    }

    [Fact]
    public void A_plot_of_a_components_output_is_listed_when_the_component_changes()
    {
        string Sheet(string output, string data, byte look) => new SheetBuilder().Component(10, output, data).Plot(60, PlotOf("f"), look: look).Build();
        Assert.Contains("~ [plot] at the top of the sheet: the plotted data changed",
            WorksheetDiff.Compare(Sheet("f", "1 2 3", 1), Sheet("f", "1 2 4", 2)).Lines());
        Assert.Single(WorksheetDiff.Compare(Sheet("other", "1 2 3", 1), Sheet("other", "1 2 4", 2)).Items);
    }

    [Fact]
    public void A_redrawn_plot_is_not_a_change_unless_something_it_uses_changed()
    {
        var older = DependentSheet("1", "1", 1, PlotOf("f"));
        Assert.Empty(WorksheetDiff.Compare(older, DependentSheet("1", "1", 2, PlotOf("f"))).Items);           // only redrawn
        Assert.Equal(ChangeKind.Moved, Assert.Single(WorksheetDiff.Compare(older, DependentSheet("1", "1", 2, PlotOf("f"), 200)).Items).Kind);
        Assert.Single(WorksheetDiff.Compare(older, DependentSheet("1", "2", 2, PlotOf("f"))).Items);          // f doesn't use b
        Assert.Single(WorksheetDiff.Compare(older, DependentSheet("2", "1", 1, PlotOf("f"))).Items);          // not redrawn
        // g's parameter happens to be called b; the sheet's b doesn't matter to it.
        Assert.Single(WorksheetDiff.Compare(DependentSheet("1", "1", 1, PlotOf("g")), DependentSheet("1", "2", 2, PlotOf("g"))).Items);
    }

    [Fact]
    public void A_redrawn_plot_is_a_change_if_the_same_Mathcad_drew_both_sheets()
    {
        // E.g. a plot of data read from a file: nothing in the sheet itself changed.
        string Sheet(byte look, byte eqLook, double width = 200) =>
            new SheetBuilder().DrawnEq(10, "a", "1", eqLook).DrawnEq(20, "b", "2", eqLook).Plot(40, PlotOf("f"), look: look, width: width).Build();
        var older = Sheet(1, 1);
        Assert.Equal(["~ [plot] below “b := 2”: the plotted data changed"], WorksheetDiff.Compare(older, Sheet(2, 1)).Lines());
        Assert.Empty(WorksheetDiff.Compare(older, Sheet(1, 1)).Items);
        Assert.Empty(WorksheetDiff.Compare(older, Sheet(2, 2)).Items); // another computer's Mathcad draws everything differently
        // A bigger picture differs because of its size; that doesn't say the data changed.
        Assert.Equal(["~ [plot] below “b := 2”: resized 200×150 → 300×150 pt"], WorksheetDiff.Compare(older, Sheet(2, 1, 300)).Lines());
    }

    [Fact]
    public void Mathcads_own_variation_in_a_plots_size_is_not_a_resize()
    {
        string Sheet(double width, int px) =>
            new SheetBuilder().Eq(10, "a", "1").Plot(40, PlotOf("f"), width: width, pixelWidth: px).Build();
        var older = Sheet(343.5, 458);
        Assert.Empty(WorksheetDiff.Compare(older, Sheet(352.5, 458)).Items);  // saved at another zoom: same picture
        Assert.Empty(WorksheetDiff.Compare(older, Sheet(400, 458)).Items);
        Assert.Empty(WorksheetDiff.Compare(older, Sheet(339, 452)).Items);    // narrower axis numbers
        Assert.Single(WorksheetDiff.Compare(older, Sheet(400, 533)).Items);   // really resized
        // An autosave has no pictures to go by.
        Assert.Empty(WorksheetDiff.Compare(older, Regex.Replace(Sheet(352.5, 458), "<rendering[^>]*>", "")).Items);
    }

    /// <summary>The start of a plot item: the region's place on the page and its id.</summary>
    private static byte[] Placed(int top, byte[] plot) => [.. "shpRect"u8, .. BitConverter.GetBytes(top), .. BitConverter.GetBytes(top * 7), .. plot];

    [Fact]
    public void A_plot_pushed_down_the_page_is_moved_not_changed()
    {
        // Mathcad stores the region's position and id in the plot item too.
        var older = new SheetBuilder().Eq(10, "a", "1").Plot(40, Placed(40, PlotOf("f"))).Plot3D(300, Id3D("M"), Placed(300, new Plot3DWriter().Build())).Build();
        var newer = new SheetBuilder().Eq(10, "a", "1").Plot(80, Placed(80, PlotOf("f"))).Plot3D(340, Id3D("M"), Placed(340, new Plot3DWriter().Build())).Build();
        var diff = WorksheetDiff.Compare(older, newer);
        Assert.Equal([ChangeKind.Moved, ChangeKind.Moved], diff.Items.Select(i => i.Kind));
    }

    private static string Id3D(string name) => $"<ml:id xml:space=\"preserve\">{name}</ml:id>";

    [Fact]
    public void A_3D_plot_says_what_it_shows_and_what_changed()
    {
        string Sheet(string inputs, Plot3DWriter plot, string a = "1", byte look = 1) =>
            new SheetBuilder().Eq(10, "a", a).Math(20, $"<ml:define>{Id3D("M")}{Id3D("a")}</ml:define>").Plot3D(40, inputs, plot.Build(), look).Build();
        const string At = "[3D plot] below “M := a”";
        var older = Sheet(Id3D("M"), new Plot3DWriter());

        Assert.Equal([$"+ {At}: surface plot of M"],
            WorksheetDiff.Compare(new SheetBuilder().Eq(10, "a", "1").Math(20, $"<ml:define>{Id3D("M")}{Id3D("a")}</ml:define>").Build(), older).Lines());
        Assert.Equal([$"~ {At}: M: surface → contour; z limits auto → 0..5; added title “T”; rotated"],
            WorksheetDiff.Compare(older, Sheet(Id3D("M"), new Plot3DWriter { Types = [1], ZTyped = (0, 5), Title = "T", Tilt = 1 })).Lines());
        Assert.Equal([$"~ {At}: added N"],
            WorksheetDiff.Compare(older, Sheet($"<ml:sequence>{Id3D("M")}{Id3D("N")}</ml:sequence>", new Plot3DWriter { Types = [0, 2] })).Lines());
        Assert.Equal([$"~ {At}: M → N"], WorksheetDiff.Compare(older, Sheet(Id3D("N"), new Plot3DWriter())).Lines());
        // Resizing also changes the stored size; that alone isn't a changed plot.
        Assert.Empty(WorksheetDiff.Compare(older, Sheet(Id3D("M"), new Plot3DWriter { Width = 9000 })).Items);
        // Redrawn from changed data, within the same range.
        Assert.Contains($"~ {At}: the plotted data changed", WorksheetDiff.Compare(older, Sheet(Id3D("M"), new Plot3DWriter(), "2", 2)).Lines());
        Assert.Empty(WorksheetDiff.Compare(older, Sheet(Id3D("M"), new Plot3DWriter(), look: 2)).Items);
    }

    [Fact]
    public void An_unreadable_3D_plot_is_still_compared()
    {
        string Sheet(string input, string item) => new SheetBuilder().Plot3D(40, Id3D(input), Encoding.UTF8.GetBytes(item)).Build();
        Assert.Equal(["~ [3D plot] at the top of the sheet: data or settings changed"], WorksheetDiff.Compare(Sheet("M", "one"), Sheet("M", "two")).Lines());
        Assert.Equal(["+ [3D plot] at the top of the sheet: M"], WorksheetDiff.Compare(new SheetBuilder().Build(), Sheet("M", "one")).Lines());
    }

    [Fact]
    public void A_picture_whose_image_changes_is_detected_even_with_the_same_item_number()
    {
        var older = new SheetBuilder().Eq(10, "a", "1").Picture(40, 64, 48, tag: 1).Build();
        var newer = new SheetBuilder().Eq(10, "a", "1").Picture(40, 64, 48, tag: 2).Build();
        Assert.Equal(["~ [picture] below “a := 1”: image changed"], WorksheetDiff.Compare(older, newer).Lines());
    }

    [Fact]
    public void Replaced_and_resized_pictures_say_how()
    {
        var older = new SheetBuilder().Eq(10, "a", "1").Picture(40, 64, 48, width: 100, height: 80).Build();
        var newer = new SheetBuilder().Eq(10, "a", "1").Picture(40, 640, 480, width: 150, height: 120).Build();
        Assert.Equal(["~ [picture] below “a := 1”: image replaced (64×48 px → 640×480 px); resized 100×80 → 150×120 pt"],
            WorksheetDiff.Compare(older, newer).Lines());

        var resizedOnly = new SheetBuilder().Eq(10, "a", "1").Picture(40, 64, 48, width: 50, height: 40).Build();
        Assert.Equal(["~ [picture] below “a := 1”: resized 100×80 → 50×40 pt"], WorksheetDiff.Compare(older, resizedOnly).Lines());
    }

    [Fact]
    public void Added_and_removed_plots_are_listed()
    {
        var older = new SheetBuilder().Plot(5, "first").Eq(100, "b", "2").Build();
        var newer = new SheetBuilder().Eq(100, "b", "2").Plot(300, "second").Build();
        Assert.Equal(["− [plot] at the top of the sheet", "+ [plot] below “b := 2”"], WorksheetDiff.Compare(older, newer).Lines());
    }

    [Fact]
    public void Image_sizes_are_read_from_png_and_jpeg_headers()
    {
        Assert.Equal((640, 480), WorksheetDiff.ImageSize(Png(640, 480)));
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 11, 8, 0x01, 0xE0, 0x02, 0x80, 3, 0, 0, 0];
        Assert.Equal((640, 480), WorksheetDiff.ImageSize(jpeg));
        Assert.Equal((0, 0), WorksheetDiff.ImageSize([1, 2, 3]));
        Assert.Equal((0, 0), WorksheetDiff.ImageSize(null));
    }

    private const string ShippedSheet = @"C:\Program Files (x86)\Mathcad\Mathcad 15\Resource Center\EN\qsheet\Applications\dampharm.xmcd";

    [Fact]
    public void Real_Mathcad_sheet_renumbered_is_unchanged_and_one_edited_plot_is_found()
    {
        if (!File.Exists(ShippedSheet)) return; // needs a local Mathcad 15 install
        var xml = WorksheetValidator.ReadWorksheetXml(File.ReadAllBytes(ShippedSheet), ".xmcd")!;
        var regions = WorksheetDiff.ReadRegions(xml);
        var plots = regions.Where(r => r.Kind == "plot").ToList();
        Assert.NotEmpty(plots);
        Assert.All(plots, p => Assert.DoesNotContain("missing", p.Graphic!.ContentHash));
        Assert.All(plots, p => Assert.True(WorksheetDiff.ImageSize(p.Graphic!.Image).Width > 0));
        Assert.Contains(regions, r => r.Kind == "picture" && r.Graphic!.PixelWidth > 0);

        // Mathcad renumbers binary items on save; that alone must not look like a change.
        var renumbered = Regex.Replace(xml, @"(item-id(?:ref)?="")(\d+)("")", m => $"{m.Groups[1].Value}{int.Parse(m.Groups[2].Value) + 1000}{m.Groups[3].Value}");
        Assert.Empty(WorksheetDiff.Compare(xml, renumbered).Items);

        // Edit the first plot's definition: exactly that plot is reported.
        var plotItem = Regex.Match(xml, @"<plot [^>]*item-idref=""(\d+)""").Groups[1].Value;
        var edited = Regex.Replace(xml, $@"(<item item-id=""{plotItem}"" content-encoding=""gzip"">)[^<]+",
            m => m.Groups[1].Value + Gzip(Encoding.UTF8.GetBytes("edited plot")));
        var diff = WorksheetDiff.Compare(xml, edited);
        var change = Assert.Single(diff.Items);
        Assert.Equal(("plot", ChangeKind.Changed), (change.Any.Kind, change.Kind));
        Assert.StartsWith("~ [plot] below “", Assert.Single(diff.Lines()));
    }
}
