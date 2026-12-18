using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class DigestTests
{
    [Fact]
    public void Stamp_then_compute_matches()
    {
        var text = Fixtures.Worksheet();
        Assert.Equal(WorksheetDigest.ReadStored(text), WorksheetDigest.Compute(text));
    }

    [Fact]
    public void Digest_excludes_its_own_line()
    {
        // Known value: MD5 of the file text with the digest PI line removed (verified against a real Mathcad 15 save).
        var text = "<?xml version=\"1.0\"?>\r\n<?validation-md5-digest 00000000000000000000000000000000?>\r\n<worksheet/>";
        var expected = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(
            System.Text.Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?>\r\n<worksheet/>")));
        Assert.Equal(expected, WorksheetDigest.Compute(text));
    }

    [Fact]
    public void Stamp_inserts_digest_when_missing()
    {
        var stamped = WorksheetDigest.Stamp("<?xml version=\"1.0\"?>\r\n<worksheet/>");
        Assert.StartsWith("<?xml version=\"1.0\"?>\r\n<?validation-md5-digest ", stamped);
        Assert.Equal(WorksheetDigest.ReadStored(stamped), WorksheetDigest.Compute(stamped));
    }
}

public class ValidatorTests
{
    private readonly WorksheetValidator _noSchema = new(null);

    [Fact]
    public void Good_file_is_valid()
    {
        var r = _noSchema.ValidateBytes(Fixtures.Bytes(Fixtures.Worksheet()), ".xmcd");
        Assert.Equal(ValidationStatus.Valid, r.Status);
        Assert.True(r.IsGood);
    }

    [Fact]
    public void Truncated_file_is_malformed()
    {
        var text = Fixtures.Worksheet();
        var r = _noSchema.ValidateBytes(Fixtures.Bytes(text[..(text.Length * 2 / 3)]), ".xmcd");
        Assert.Equal(ValidationStatus.Malformed, r.Status);
        Assert.False(r.IsGood);
    }

    [Fact]
    public void Empty_file_is_malformed() =>
        Assert.Equal(ValidationStatus.Malformed, _noSchema.ValidateBytes([], ".xmcd").Status);

    [Fact]
    public void Edited_content_is_a_digest_warning_not_corruption()
    {
        var text = Fixtures.Worksheet("hello").Replace(">hello<", ">hellp<");
        var r = _noSchema.ValidateBytes(Fixtures.Bytes(text), ".xmcd");
        Assert.Equal(ValidationStatus.DigestMismatch, r.Status);
        Assert.True(r.IsGood);
    }

    [Fact]
    public void Older_format_digest_is_not_judged()
    {
        var text = Fixtures.Worksheet().Replace("version=\"3.0.3\"", "version=\"2.0.2\"");
        Assert.Equal(ValidationStatus.NoDigest, _noSchema.ValidateBytes(Fixtures.Bytes(text), ".xmcd").Status);
    }

    [Fact]
    public void Missing_digest_is_still_good()
    {
        var text = string.Join("\r\n", Fixtures.Worksheet().Split("\r\n").Where(l => !l.StartsWith("<?validation")));
        var r = _noSchema.ValidateBytes(Fixtures.Bytes(text), ".xmcd");
        Assert.Equal(ValidationStatus.NoDigest, r.Status);
        Assert.True(r.IsGood);
    }

    [Fact]
    public void Legacy_mcd_is_unsupported() =>
        Assert.Equal(ValidationStatus.Unsupported, _noSchema.ValidateBytes([1, 2, 3], ".mcd").Status);

    [Fact]
    public void Non_worksheet_xml_is_unsupported() =>
        Assert.Equal(ValidationStatus.Unsupported, _noSchema.ValidateBytes(Fixtures.Bytes("<?xml version=\"1.0\"?><foo/>"), ".xmcd").Status);

    private static readonly string TemplateDir = Path.Combine(Path.GetDirectoryName(Fixtures.MathcadSchemaDir)!, "template", "EN");

    [Fact]
    public void Schema_catches_invalid_element_when_mathcad_installed()
    {
        var template = Path.Combine(TemplateDir, "Normal.xmct");
        if (!File.Exists(template)) return; // Mathcad not installed on this machine
        var v = new WorksheetValidator(Fixtures.MathcadSchemaDir);
        Assert.True(v.HasSchema, v.SchemaError);
        var text = File.ReadAllText(template);
        Assert.True(v.ValidateBytes(Fixtures.Bytes(text), ".xmct").IsGood);
        var broken = WorksheetDigest.Stamp(text.Replace("<regions>", "<regions><bogus/>"));
        var r = v.ValidateBytes(Fixtures.Bytes(broken), ".xmct");
        Assert.Equal(ValidationStatus.SchemaInvalid, r.Status);
        Assert.Contains(r.Messages, m => m.Contains("bogus"));
    }

    [Fact]
    public void Mathcads_own_templates_are_not_flagged_as_corrupt()
    {
        if (!Directory.Exists(TemplateDir)) return;
        var v = new WorksheetValidator(Fixtures.MathcadSchemaDir);
        foreach (var f in Directory.EnumerateFiles(TemplateDir, "*.xmct"))
        {
            var r = v.ValidateFile(f);
            Assert.True(r.IsGood, $"{Path.GetFileName(f)}: {r.Summary}");
        }
    }
}
