using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class MathTextTests
{
    private const string Ns = "xmlns:ml=\"http://schemas.mathsoft.com/math30\"";

    private static string AddNs(string inner) => MathText.Render(inner.Insert(inner.IndexOf('>') - (inner[inner.IndexOf('>') - 1] == '/' ? 1 : 0), " " + Ns));

    private static string Id(string n) => $"<ml:id xml:space=\"preserve\">{n}</ml:id>";
    private static string Real(string v) => $"<ml:real>{v}</ml:real>";
    private static string Apply(string op, params string[] args) => $"<ml:apply><ml:{op}/>{string.Concat(args)}</ml:apply>";

    [Fact]
    public void Definitions_and_arithmetic()
    {
        Assert.Equal("F := m·a + 1", AddNs($"<ml:define>{Id("F")}{Apply("plus", Apply("mult", Id("m"), Id("a")), Real("1"))}</ml:define>"));
        Assert.Equal("bad := nope + 1", AddNs($"<ml:define>{Id("bad")}{Apply("plus", Id("nope"), Real("1"))}</ml:define>"));
    }

    [Fact]
    public void Parentheses_follow_precedence()
    {
        Assert.Equal("a·(b + c)", AddNs(Apply("mult", Id("a"), Apply("plus", Id("b"), Id("c")))));
        Assert.Equal("a − (b − c)", AddNs(Apply("minus", Id("a"), Apply("minus", Id("b"), Id("c")))));
        Assert.Equal("(a + b)^2", AddNs(Apply("pow", Apply("plus", Id("a"), Id("b")), Real("2"))));
        Assert.Equal("−x^2", AddNs(Apply("neg", Apply("pow", Id("x"), Real("2")))));
    }

    [Fact]
    public void Functions_evaluation_subscripts_and_matrices()
    {
        Assert.Equal("f(x) := x^2",
            AddNs($"<ml:define><ml:function>{Id("f")}<ml:boundVars>{Id("x")}</ml:boundVars></ml:function>{Apply("pow", Id("x"), Real("2"))}</ml:define>"));
        Assert.Equal("f(3) = 9", AddNs($"<ml:eval><ml:apply>{Id("f")}{Real("3")}</ml:apply><ml:result>{Real("9")}</ml:result></ml:eval>"));
        Assert.Equal("v.max", AddNs("<ml:id xml:space=\"preserve\" subscript=\"max\">v</ml:id>"));
        Assert.Equal("[1 2; 3 4]", AddNs($"<ml:matrix rows=\"2\" cols=\"2\">{Real("1")}{Real("3")}{Real("2")}{Real("4")}</ml:matrix>"));
        Assert.Equal("A[i, j]", AddNs(Apply("indexer", Id("A"), Id("i"), Id("j"))));
        Assert.Equal("i := 0..10", AddNs($"<ml:define>{Id("i")}<ml:range>{Real("0")}{Real("10")}</ml:range></ml:define>"));
    }

    [Fact]
    public void Unknown_elements_still_render_readably()
    {
        Assert.Equal("summation(k, 1, n, k)", AddNs(Apply("summation", Id("k"), Real("1"), Id("n"), Id("k"))));
    }

    private static string Lambda(string v, string body) => $"<ml:lambda><ml:boundVars>{Id(v)}</ml:boundVars>{body}</ml:lambda>";
    private static string Bounds(string from, string to) => $"<ml:bounds>{from}{to}</ml:bounds>";
    private static string Call(string f, string x) => $"<ml:apply>{Id(f)}{Id(x)}</ml:apply>";

    [Fact]
    public void Calculus_reads_like_math()
    {
        // Shapes as stored in Mathcad 15's own sample sheets.
        Assert.Equal("d/dx f(x)", AddNs(Apply("derivative", Lambda("x", Call("f", "x")))));
        Assert.Equal("d^2/dt^2 θ", AddNs(Apply("derivative", Lambda("t", Id("θ")), $"<ml:degree>{Real("2")}</ml:degree>")));
        Assert.Equal("f'(x) := 0.5·(d/dx f(x))", AddNs(
            "<ml:define><ml:function>" + Id("f'") + "<ml:boundVars>" + Id("x") + "</ml:boundVars></ml:function>" +
            Apply("mult", Real("0.5"), $"<ml:parens>{Apply("derivative", Lambda("x", Call("f", "x")))}</ml:parens>") + "</ml:define>"));

        Assert.Equal("∫(0..1) f(t1) dt1", AddNs(
            $"<ml:apply><ml:integral auto-algorithm=\"false\" algorithm=\"adaptive\"/>{Lambda("t1", Call("f", "t1"))}{Bounds(Real("0"), Real("1"))}</ml:apply>"));
        Assert.Equal("∫ f(x) dx", AddNs(Apply("integral", Lambda("x", Call("f", "x")))));

        Assert.Equal("Σ(n=0..N) g(n)", AddNs(Apply("summation", Lambda("n", Call("g", "n")), Bounds(Real("0"), Id("N")))));
        Assert.Equal("Σ(i) v[i]", AddNs(Apply("summation", Lambda("i", Apply("indexer", Id("v"), Id("i"))))));
        Assert.Equal("∏(i=0..3) (s − i)", AddNs(Apply("product", Lambda("i", Apply("minus", Id("s"), Id("i"))), Bounds(Real("0"), Real("3")))));

        Assert.Equal("lim(x→0) 1/x", AddNs(Apply("limit", Lambda("x", Apply("div", Real("1"), Id("x"))), Real("0"))));
        Assert.Equal("lim(x→p⁻) h(x)", AddNs(
            $"<ml:apply><ml:limit direction=\"left\"/>{Lambda("x", Call("h", "x"))}{Id("p")}</ml:apply>"));

        // A sum is one term: what follows it is not part of its body.
        Assert.Equal("Σ(n=0..N) g(n) + 1", AddNs(Apply("plus", Apply("summation", Lambda("n", Call("g", "n")), Bounds(Real("0"), Id("N"))), Real("1"))));
    }

    [Fact]
    public void Live_xml_from_Mathcad_renders()
    {
        Assert.Equal("bad2 := zzz·2", MathText.Render(
            "<ml:define xmlns:ml=\"http://schemas.mathsoft.com/math30\">\n <ml:id xml:space=\"preserve\">bad2</ml:id>\n <ml:apply>\n  <ml:mult/>\n  <ml:id xml:space=\"preserve\">zzz</ml:id>\n  <ml:real>2</ml:real>\n </ml:apply>\n</ml:define>"));
    }
}

public class WorksheetDiffTests
{
    private const string Ml = "http://schemas.mathsoft.com/math30";

    private static string Sheet(params string[] regions) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<worksheet version=\"3.0.3\" xmlns=\"http://schemas.mathsoft.com/worksheet30\" " +
        $"xmlns:ml=\"{Ml}\"><regions>{string.Concat(regions)}</regions></worksheet>";

    private static int _id;

    private static string Eq(double left, double top, string name, string value, string? error = null) =>
        $"<region region-id=\"{++_id}\" left=\"{left}\" top=\"{top}\" width=\"40\" height=\"12\"><math{(error is null ? "" : $" error=\"{error}\"")}>" +
        $"<ml:define><ml:id xml:space=\"preserve\">{name}</ml:id><ml:real>{value}</ml:real></ml:define></math><rendering item-idref=\"{_id}\"/></region>";

    private static string Text(double left, double top, string words) =>
        $"<region region-id=\"{++_id}\" left=\"{left}\" top=\"{top}\" width=\"80\" height=\"12\"><text><p style=\"Normal\">{words}</p></text></region>";

    [Fact]
    public void Reports_added_removed_changed_and_unchanged()
    {
        var older = Sheet(Eq(10, 10, "a", "1"), Eq(10, 40, "b", "2"), Eq(10, 70, "c", "3"), Text(200, 10, "Problem 1"));
        var newer = Sheet(Eq(10, 10, "a", "1"), Eq(10, 40, "b", "5"), Eq(10, 100, "d", "4", "This variable is undefined."), Text(200, 10, "Problem 1"));

        var diff = WorksheetDiff.Compare(older, newer);

        Assert.Equal(2, diff.Unchanged);
        Assert.Equal("1 changed, 1 added, 1 removed", diff.Summary);
        Assert.Equal(new[]
        {
            "~ b := 2   →   b := 5",
            "− c := 3",
            "+ d := 4   ⚠ This variable is undefined.",
        }, diff.Lines());
    }

    [Fact]
    public void Ids_and_pictures_do_not_matter_but_moves_are_reported()
    {
        var older = Sheet(Eq(10, 10, "a", "1"), Eq(10, 40, "b", "2"));
        var newer = Sheet(Eq(10, 10, "a", "1"), Eq(10, 200, "b", "2")); // fresh ids and pictures; b moved down
        var diff = WorksheetDiff.Compare(older, newer);
        Assert.Equal(1, diff.Unchanged);
        Assert.Equal("1 moved", diff.Summary);
        Assert.Equal(["↕ moved: b := 2"], diff.Lines());
    }

    [Fact]
    public void Edited_text_and_unnamed_equations_pair_by_position()
    {
        var older = Sheet(Text(10, 10, "Part a"), $"<region region-id=\"90\" left=\"10\" top=\"40\" width=\"1\" height=\"1\"><math><ml:id xml:space=\"preserve\">x</ml:id></math></region>");
        var newer = Sheet(Text(10, 12, "Part a, revised"), $"<region region-id=\"91\" left=\"12\" top=\"40\" width=\"1\" height=\"1\"><math><ml:id xml:space=\"preserve\">y</ml:id></math></region>");
        Assert.Equal(new[] { "~ [text] Part a   →   Part a, revised", "~ x   →   y" }, WorksheetDiff.Compare(older, newer).Lines());
    }

    [Fact]
    public void Identical_sheets_have_no_changes()
    {
        var s = Sheet(Eq(10, 10, "a", "1"), Text(10, 40, "hello"));
        var diff = WorksheetDiff.Compare(s, s);
        Assert.Empty(diff.Items);
        Assert.Equal("No changes to equations, text, plots or pictures.", diff.Summary);
    }

    [Fact]
    public void Default_style_written_or_left_out_is_the_same_equation()
    {
        // Mathcad's samples write <ml:mult style="default">; Mathcad 15 re-saves it as <ml:mult/>.
        static string Product(string mult) =>
            "<region region-id=\"95\" left=\"36\" top=\"174\" width=\"108\" height=\"15\"><math><ml:define>" +
            "<ml:id xml:space=\"preserve\">g</ml:id>" +
            $"<ml:apply>{mult}<ml:id xml:space=\"preserve\">a</ml:id><ml:id xml:space=\"preserve\">b</ml:id></ml:apply>" +
            "</ml:define></math></region>";

        var shipped = Sheet(Product("<ml:mult style=\"default\"></ml:mult>"));
        var resaved = Sheet(Product("<ml:mult/>"));
        Assert.Empty(WorksheetDiff.Compare(shipped, resaved).Items);

        // Any other style changes how the product is shown, so it still counts.
        var spaced = Sheet(Product("<ml:mult style=\"space\"/>"));
        Assert.Single(WorksheetDiff.Compare(resaved, spaced).Items);
    }
}
