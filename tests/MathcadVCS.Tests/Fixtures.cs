using System.Text;
using System.Text.RegularExpressions;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

/// <summary>A test that uses files from a local Mathcad 15 install, reported as skipped where there is none.</summary>
internal sealed class MathcadFactAttribute : FactAttribute
{
    public MathcadFactAttribute()
    {
        if (!Directory.Exists(Fixtures.MathcadDir)) Skip = "Needs a local Mathcad 15 install.";
    }
}

internal static class Fixtures
{
    /// <summary>The local Mathcad 15 install. Set MATHCADVCS_TEST_MATHCAD to use another folder, or a missing one to test without.</summary>
    public static readonly string MathcadDir =
        Environment.GetEnvironmentVariable("MATHCADVCS_TEST_MATHCAD") is { Length: > 0 } dir ? dir : @"C:\Program Files (x86)\Mathcad\Mathcad 15";
    public static readonly string MathcadSchemaDir = Path.Combine(MathcadDir, "schema");
    private static readonly string BlankTemplate = Path.Combine(MathcadDir, "template", "EN", "Normal.xmct");

    /// <summary>Mathcad's blank template, or a minimal blank worksheet where Mathcad isn't installed.</summary>
    public static string BlankWorksheet() => File.Exists(BlankTemplate)
        ? File.ReadAllText(BlankTemplate)
        : WorksheetDigest.Stamp(Regex.Replace(Worksheet(), "<regions>.*</regions>", "<regions></regions>", RegexOptions.Singleline));

    /// <summary>A minimal worksheet in Mathcad 15's layout with a correct digest (CRLF, like Mathcad writes).</summary>
    public static string Worksheet(string variable = "x", string revision = "1", string versionId = "C3F2FBDF-E99D-4883-989E-E70C04242C5A",
        string documentId = "1DFF23F3-DCC4-4E44-9573-24D009EE09E5")
    {
        var body = string.Join("\r\n",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?>",
            "<worksheet version=\"3.0.3\" xmlns=\"http://schemas.mathsoft.com/worksheet30\" xmlns:ml=\"http://schemas.mathsoft.com/math30\">",
            "\t<metadata>",
            "\t\t<generator>Mathcad Professional 14.1</generator>",
            "\t\t<identityInfo>",
            $"\t\t\t<revision>{revision}</revision>",
            $"\t\t\t<documentID>{documentId}</documentID>",
            $"\t\t\t<versionID>{versionId}</versionID>",
            "\t\t</identityInfo>",
            "\t</metadata>",
            "\t<regions>",
            "\t\t<region region-id=\"1\" left=\"96\" top=\"140\">",
            $"\t\t\t<math><ml:id xml:space=\"preserve\">{variable}</ml:id></math>",
            "\t\t</region>",
            "\t</regions>",
            "</worksheet>");
        return WorksheetDigest.Stamp(body);
    }

    public static byte[] Bytes(string text) => new UTF8Encoding(false).GetBytes(text);

    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "MathcadVCS.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}
