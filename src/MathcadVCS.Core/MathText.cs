using System.Text;
using System.Xml.Linq;

namespace MathcadVCS.Core;

/// <summary>
/// Renders a Mathcad 15 math expression (the math30 XML inside a region's &lt;math&gt;, or IMathInterface.XML) as one
/// line of readable text, e.g. <c>F := m·a + 1</c>. Meant for showing what changed between versions, not for parsing:
/// common operators get their usual symbols and parentheses are added by precedence; anything unfamiliar is shown as
/// <c>name(arguments)</c> so it still reads sensibly and still differs when it changes.
/// </summary>
public static class MathText
{
    public static readonly XNamespace Ml = "http://schemas.mathsoft.com/math30";

    public static string Render(string expressionXml) => Render(XElement.Parse(expressionXml));

    public static string Render(XElement e) => R(e).Text;

    /// <summary>For a definition (:=, ≡, ←), the text of what is defined (e.g. "F" or "f(x)"); otherwise null.</summary>
    public static string? DefinedName(XElement e) =>
        e.Name.LocalName is "define" or "globalDefine" or "localDefine" && e.Elements().FirstOrDefault() is { } lhs ? R(lhs).Text : null;

    private const int Lowest = 0, Assign = 1, Or = 2, And = 3, Compare = 4, Range = 5, Add = 6, Mul = 7, Unary = 8, Power = 9, Postfix = 10, Atom = 11;

    private readonly record struct Out(string Text, int Prec);

    private static Out R(XElement e)
    {
        var kids = e.Elements().ToList();
        switch (e.Name.LocalName)
        {
            case "id":
                var name = e.Value.Trim();
                return new(e.Attribute("subscript")?.Value is { Length: > 0 } sub ? $"{name}.{sub}" : name, Atom);
            case "real": return new(e.Value.Trim(), Atom);
            case "str": return new($"\"{e.Value}\"", Atom);
            case "imag": return new(e.Value.Trim() + (e.Attribute("symbol")?.Value ?? "i"), Atom);
            case "placeholder": return new("■", Atom);
            case "parens": return new($"({Join(kids, ", ")})", Atom);
            case "sequence": return new(Join(kids, ", "), Lowest);
            case "define": return Infix(kids, " := ", Assign);
            case "globalDefine": return Infix(kids, " ≡ ", Assign);
            case "localDefine": return Infix(kids, " ← ", Assign);
            case "eval":
            {
                var expr = kids.FirstOrDefault(k => k.Name.LocalName is not ("unitOverride" or "result"));
                var result = kids.FirstOrDefault(k => k.Name.LocalName == "result")?.Elements().FirstOrDefault();
                var unit = kids.FirstOrDefault(k => k.Name.LocalName == "unitOverride")?.Elements().FirstOrDefault();
                var text = (expr is null ? "■" : R(expr).Text) + " =" + (result is null ? "" : " " + R(result).Text) + (unit is null ? "" : " " + R(unit).Text);
                return new(text, Assign);
            }
            case "symEval":
            {
                var expr = kids.FirstOrDefault(k => k.Name.LocalName is not ("command" or "symResult"));
                var result = kids.FirstOrDefault(k => k.Name.LocalName == "symResult")?.Elements().FirstOrDefault();
                return new((expr is null ? "■" : R(expr).Text) + " →" + (result is null ? "" : " " + R(result).Text), Assign);
            }
            case "function":
            {
                var fname = kids.FirstOrDefault(k => k.Name.LocalName != "boundVars");
                var args = kids.FirstOrDefault(k => k.Name.LocalName == "boundVars")?.Elements().ToList() ?? [];
                return new($"{(fname is null ? "?" : R(fname).Text)}({Join(args, ", ")})", Atom);
            }
            case "range": return Infix(kids, "..", Range);
            case "matrix":
            {
                var rows = int.TryParse(e.Attribute("rows")?.Value, out var r) ? r : 0;
                var cols = int.TryParse(e.Attribute("cols")?.Value, out var c) ? c : 0;
                if (rows > 0 && cols > 0 && rows * cols == kids.Count)
                {
                    // Mathcad stores matrix elements column by column.
                    var lines = Enumerable.Range(0, rows).Select(i =>
                        string.Join(" ", Enumerable.Range(0, cols).Select(j => R(kids[j * rows + i]).Text)));
                    return new($"[{string.Join("; ", lines)}]", Atom);
                }
                return new($"[{Join(kids, " ")}]", Atom);
            }
            case "unitedValue": return new(string.Join(" ", kids.Select(k => R(k).Text)), Mul);
            case "program": return new("{ " + string.Join("; ", kids.Select(k => R(k).Text)) + " }", Atom);
            case "ifThen": return kids.Count == 2 ? new($"{R(kids[1]).Text} if {R(kids[0]).Text}", Lowest) : Generic(e, kids);
            case "otherwise": return new($"{Join(kids, ", ")} otherwise", Lowest);
            case "return": return new($"return {Join(kids, ", ")}", Lowest);
            case "apply": return Apply(kids);
            case "boundVars": return new(Join(kids, ", "), Lowest);
        }
        // u:unitMonomial and friends: show the unit names.
        if (e.Name.NamespaceName.Contains("units", StringComparison.Ordinal))
            return new(string.Join("·", e.DescendantsAndSelf().Where(d => !d.HasElements && d.Value.Trim().Length > 0)
                .Select(d => d.Value.Trim() + (d.Attribute("power")?.Value is { } p && p != "1" ? "^" + p : ""))), Atom);
        return Generic(e, kids);
    }

    private static Out Apply(List<XElement> kids)
    {
        if (kids.Count == 0) return new("?", Atom);
        var op = kids[0];
        var args = kids.Skip(1).ToList();
        var opName = op.Name.Namespace == Ml && !op.HasElements && op.Value.Trim().Length == 0 ? op.Name.LocalName : null;
        switch (opName, args.Count)
        {
            case ("plus", _): return Infix(args, " + ", Add);
            case ("minus", 2): return Infix(args, " − ", Add, rightStrict: true);
            case ("minus" or "neg", 1): return new("−" + Wrap(args[0], Unary), Unary);
            case ("mult", _): return Infix(args, op.Attribute("style")?.Value == "space" ? " " : "·", Mul);
            case ("div", 2): return Infix(args, "/", Mul, rightStrict: true);
            case ("crossProduct", _): return Infix(args, " × ", Mul);
            case ("pow", 2): return new($"{Wrap(args[0], Power + 1)}^{Wrap(args[1], Power)}", Power);
            case ("equal", _): return Infix(args, " = ", Compare);
            case ("notEqual", _): return Infix(args, " ≠ ", Compare);
            case ("lessThan", _): return Infix(args, " < ", Compare);
            case ("greaterThan", _): return Infix(args, " > ", Compare);
            case ("lessOrEqual", _): return Infix(args, " ≤ ", Compare);
            case ("greaterOrEqual", _): return Infix(args, " ≥ ", Compare);
            case ("and", _): return Infix(args, " ∧ ", And);
            case ("or", _): return Infix(args, " ∨ ", Or);
            case ("xor", _): return Infix(args, " ⊕ ", Or);
            case ("not", 1): return new("¬" + Wrap(args[0], Unary), Unary);
            case ("absval", 1): return new($"|{R(args[0]).Text}|", Atom);
            case ("determinant", 1): return new($"|{R(args[0]).Text}|", Atom);
            case ("sqrt", 1): return new($"√{Wrap(args[0], Atom)}", Unary);
            case ("nthRoot", 2): return new($"root({R(args[1]).Text}, {R(args[0]).Text})", Atom);
            case ("factorial", 1): return new(Wrap(args[0], Postfix) + "!", Postfix);
            case ("transpose", 1): return new(Wrap(args[0], Postfix) + "ᵀ", Postfix);
            case ("conjugate", 1): return new(Wrap(args[0], Postfix) + "*", Postfix);
            case ("vectorize", 1): return new($"vectorize({R(args[0]).Text})", Atom);
            case ("indexer", >= 2): return new($"{Wrap(args[0], Postfix)}[{Join(args.Skip(1), ", ")}]", Postfix);
            case ("matcol", 2): return new($"{Wrap(args[0], Postfix)}<{R(args[1]).Text}>", Postfix);
            case ("derivative" or "integral" or "summation" or "product" or "limit", _)
                when Calculus(opName, op, args) is { } calculus: return calculus;
            case (not null, _): return new($"{opName}({Join(args, ", ")})", Atom);
        }
        // Function call: the operator is an expression (usually an id).
        return new($"{Wrap(op, Postfix)}({Join(args, ", ")})", Postfix);
    }

    /// <summary>
    /// Derivatives, integrals, sums, products and limits. Mathcad stores each as the operator applied to a lambda (the
    /// variable and the body), plus &lt;bounds&gt; (integral, Σ, ∏), &lt;degree&gt; (higher derivatives) or the point a
    /// limit approaches. Shown as <c>d/dx f(x)</c>, <c>∫(0..1) f(x) dx</c>, <c>Σ(n=0..N) f(n)</c>, <c>lim(x→0⁺) g(x)</c>.
    /// Null if the shape is unfamiliar, so it falls back to the generic form.
    /// </summary>
    private static Out? Calculus(string op, XElement opElement, List<XElement> args)
    {
        if (args.FirstOrDefault() is not { } lambda || lambda.Name != Ml + "lambda") return null;
        var parts = lambda.Elements().ToList();
        if (parts.Count != 2 || parts[0].Name.LocalName != "boundVars") return null;
        var v = R(parts[0]).Text;
        var body = Wrap(parts[1], Mul);
        var extra = args.Skip(1).ToList();
        var bounds = extra.FirstOrDefault(a => a.Name == Ml + "bounds")?.Elements().ToList();
        string? From(int i) => bounds is { Count: 2 } ? R(bounds[i]).Text : null;

        switch (op)
        {
            case "derivative":
                var degree = extra.FirstOrDefault(a => a.Name == Ml + "degree")?.Elements().FirstOrDefault();
                var n = degree is null ? "" : "^" + Wrap(degree, Atom);
                return new($"d{n}/d{v}{n} {body}", Mul);
            case "integral":
                return new(bounds is { Count: 2 } ? $"∫({From(0)}..{From(1)}) {body} d{v}" : $"∫ {body} d{v}", Mul);
            case "summation" or "product":
                var symbol = op == "summation" ? "Σ" : "∏";
                return new(bounds is { Count: 2 } ? $"{symbol}({v}={From(0)}..{From(1)}) {body}" : $"{symbol}({v}) {body}", Mul);
            case "limit" when extra.Count == 1:
                var side = opElement.Attribute("direction")?.Value switch { "left" => "⁻", "right" => "⁺", _ => "" };
                return new($"lim({v}→{Wrap(extra[0], Atom)}{side}) {body}", Mul);
        }
        return null;
    }

    private static Out Infix(IEnumerable<XElement> operands, string sep, int prec, bool rightStrict = false)
    {
        var list = operands.ToList();
        var sb = new StringBuilder();
        for (var i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(sep);
            sb.Append(Wrap(list[i], rightStrict && i > 0 ? prec + 1 : prec));
        }
        return new(sb.ToString(), prec);
    }

    private static string Wrap(XElement e, int minPrec)
    {
        var o = R(e);
        return o.Prec < minPrec ? $"({o.Text})" : o.Text;
    }

    private static string Join(IEnumerable<XElement> items, string sep) => string.Join(sep, items.Select(i => R(i).Text));

    private static Out Generic(XElement e, List<XElement> kids) =>
        new(kids.Count == 0 ? e.Name.LocalName : $"{e.Name.LocalName}({Join(kids, ", ")})", Atom);
}
