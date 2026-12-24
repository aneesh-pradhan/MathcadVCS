using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Schema;

namespace MathcadVCS.Core;

public enum ValidationStatus
{
    /// <summary>Well-formed, digest matches, and schema-valid (or no schema available).</summary>
    Valid,
    /// <summary>Well-formed and schema-valid; no digest to check (older format or hand-made).</summary>
    NoDigest,
    /// <summary>
    /// Well-formed and schema-valid, but the stored digest does not match. Mathcad still opens such files
    /// (some of its own templates are like this), so this is a warning, not corruption.
    /// </summary>
    DigestMismatch,
    /// <summary>Well-formed XML that violates Mathcad's worksheet schema.</summary>
    SchemaInvalid,
    /// <summary>Not parseable XML at all: truncated, empty, or garbage.</summary>
    Malformed,
    /// <summary>Not a format this tool understands (e.g. legacy binary .mcd).</summary>
    Unsupported,
}

public sealed record ValidationResult(ValidationStatus Status, IReadOnlyList<string> Messages)
{
    /// <summary>True when the file should open in Mathcad (parses and fits the schema).</summary>
    public bool IsGood => ValidationRules.IsGood(Status);
    public string Summary => Messages.Count == 0 ? Status.ToString() : $"{Status}: {Messages[0]}";
}

public static class ValidationRules
{
    public static bool IsGood(ValidationStatus s) =>
        s is ValidationStatus.Valid or ValidationStatus.NoDigest or ValidationStatus.DigestMismatch;
}

/// <summary>
/// Checks whether a Mathcad 15 worksheet file looks intact. Three layers:
/// XML well-formedness, Mathcad's own MD5 digest, and (when Mathcad's schema folder is present) XSD validation.
/// </summary>
public sealed class WorksheetValidator
{
    private const string WorksheetNs = "http://schemas.mathsoft.com/worksheet30";
    private readonly XmlSchemaSet? _schemas;

    public string? SchemaError { get; }

    /// <param name="schemaDir">Mathcad's <c>schema</c> folder (contains worksheet30.xsd). Null disables schema checks.</param>
    public WorksheetValidator(string? schemaDir)
    {
        if (schemaDir is null) return;
        var xsd = Path.Combine(schemaDir, "worksheet30.xsd");
        if (!File.Exists(xsd)) { SchemaError = $"Schema not found: {xsd}"; return; }
        try
        {
            var set = new XmlSchemaSet { XmlResolver = new XmlUrlResolver() };
            set.Add(WorksheetNs, xsd);
            set.Compile();
            _schemas = set;
        }
        catch (Exception ex)
        {
            SchemaError = $"Could not load schema: {ex.Message}";
        }
    }

    public bool HasSchema => _schemas is not null;

    public ValidationResult ValidateFile(string path)
    {
        byte[] bytes;
        try { bytes = ReadShared(path); }
        catch (Exception ex) { return new(ValidationStatus.Malformed, [$"Could not read file: {ex.Message}"]); }
        return ValidateBytes(bytes, Path.GetExtension(path));
    }

    /// <summary>Whether files with this extension can be checked: XML worksheets, not Mathcad's old binary .mcd.</summary>
    public static bool CanCheck(string extension) => extension.ToLowerInvariant() is ".xmcd" or ".xmct" or ".xmcdz";

    public ValidationResult ValidateBytes(byte[] bytes, string extension)
    {
        extension = extension.ToLowerInvariant();
        if (bytes.Length == 0) return new(ValidationStatus.Malformed, ["File is empty."]);
        if (extension == ".xmcdz")
        {
            try { bytes = ExtractXmcdz(bytes); }
            catch (Exception ex) { return new(ValidationStatus.Malformed, [$"Not a readable .xmcdz archive: {ex.Message}"]); }
        }
        else if (!CanCheck(extension))
        {
            return new(ValidationStatus.Unsupported, [$"'{extension}' files are not XML worksheets; only .xmcd/.xmcdz can be checked."]);
        }

        var text = DecodeText(bytes);

        // 1. Well-formed XML (plus schema validation in the same pass when available).
        var schemaIssues = new List<string>();
        var formatVersion = "";
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            if (_schemas is not null)
            {
                settings.ValidationType = ValidationType.Schema;
                settings.Schemas = _schemas;
                settings.ValidationEventHandler += (_, e) =>
                {
                    if (e.Severity == XmlSeverityType.Error && schemaIssues.Count < 20)
                        schemaIssues.Add($"line {e.Exception.LineNumber}: {e.Message}");
                };
            }
            using var reader = XmlReader.Create(new StringReader(text), settings);
            var sawWorksheet = false;
            while (reader.Read())
            {
                if (!sawWorksheet && reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.LocalName != "worksheet")
                        return new(ValidationStatus.Unsupported, [$"Root element is <{reader.LocalName}>, not <worksheet>."]);
                    sawWorksheet = true;
                    formatVersion = reader.GetAttribute("version") ?? "";
                }
            }
            if (!sawWorksheet) return new(ValidationStatus.Malformed, ["No <worksheet> element."]);
        }
        catch (XmlException ex)
        {
            return new(ValidationStatus.Malformed, [$"XML error at line {ex.LineNumber}, position {ex.LinePosition}: {ex.Message}"]);
        }

        // 2. Schema violations mean Mathcad may refuse the file.
        if (schemaIssues.Count > 0) return new(ValidationStatus.SchemaInvalid, schemaIssues);

        // 3. Mathcad's own digest. Fresh Mathcad 15 saves always matched in testing, but some files Mathcad opens
        // fine (its own shipped templates) do not, so a mismatch is reported, not treated as corruption.
        // The rule was only confirmed for the worksheet 3.x format; older formats are not judged by it.
        var stored = WorksheetDigest.ReadStored(text);
        if (stored is null) return new(ValidationStatus.NoDigest, ["No validation digest in file."]);
        if (!formatVersion.StartsWith("3.", StringComparison.Ordinal))
            return new(ValidationStatus.NoDigest, [$"Digest not checked for worksheet format {formatVersion} (only 3.x is verified)."]);
        var actual = WorksheetDigest.Compute(text);
        if (!string.Equals(stored, actual, StringComparison.OrdinalIgnoreCase))
            return new(ValidationStatus.DigestMismatch, [$"Contents do not match the digest Mathcad stored ({stored}); the file was changed outside Mathcad or partially rewritten."]);
        return new(ValidationStatus.Valid, []);
    }

    /// <summary>Reads a file even while Mathcad still has it open.</summary>
    public static byte[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>The worksheet XML text of a stored file (.xmcd, .xmct or .xmcdz), or null if it has none.</summary>
    public static string? ReadWorksheetXml(byte[] bytes, string extension)
    {
        try
        {
            extension = extension.ToLowerInvariant();
            if (extension == ".xmcdz") bytes = ExtractXmcdz(bytes);
            else if (extension is not (".xmcd" or ".xmct")) return null;
            return DecodeText(bytes);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return null; }
    }

    private static string DecodeText(byte[] bytes)
    {
        // Mathcad writes UTF-8 without BOM; tolerate a BOM but keep it out of the hashed text.
        var span = bytes.AsSpan();
        if (span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) span = span[3..];
        return Encoding.UTF8.GetString(span);
    }

    private static byte[] ExtractXmcdz(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        // .xmcdz is a zip package; the worksheet XML is the largest .xml-ish part referencing <worksheet>.
        foreach (var entry in zip.Entries.OrderByDescending(e => e.Length))
        {
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var data = ms.ToArray();
            var head = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 4096));
            if (head.Contains("<worksheet", StringComparison.Ordinal)) return data;
        }
        throw new InvalidDataException("No worksheet XML found inside the archive.");
    }
}
