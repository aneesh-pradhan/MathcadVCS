using System.Text;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

internal static class Fixtures
{
    public static readonly string MathcadSchemaDir = @"C:\Program Files (x86)\Mathcad\Mathcad 15\schema";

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
