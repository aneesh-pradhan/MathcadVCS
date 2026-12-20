using System.Text;
using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class CompressionTests : IDisposable
{
    private readonly string _root = Fixtures.TempDir();
    private readonly WorksheetValidator _validator = new(null);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static string BigWorksheet(string tag) =>
        Fixtures.Worksheet(tag).Replace("</worksheet>", string.Concat(Enumerable.Repeat("<!-- style settings repeat -->\r\n", 200)) + "</worksheet>");

    [Fact]
    public void Worksheets_are_stored_compressed_and_read_back_byte_for_byte()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        var bytes = Fixtures.Bytes(BigWorksheet("a"));
        var e = s.Add(f, bytes, VersionKind.UserSave, _validator.ValidateBytes(bytes, ".xmcd"))!;

        Assert.True(e.Compressed);
        Assert.EndsWith(".xmcd.gz", s.VersionPath(f, e));
        Assert.True(e.StoredSize < bytes.Length / 4);
        Assert.Equal(bytes.Length, e.Size);
        Assert.Equal(bytes, s.ReadVersion(f, e));
        Assert.Equal(bytes, s.ReadVersion(f, s.ListVersions(f)[0])); // survives the index round trip
    }

    [Fact]
    public void Xmcdz_archives_are_stored_as_they_are()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcdz");
        var bytes = Fixtures.Bytes(BigWorksheet("a"));
        var e = s.Add(f, bytes, VersionKind.UserSave, new ValidationResult(ValidationStatus.Valid, []))!;
        Assert.False(e.Compressed);
        Assert.EndsWith(".xmcdz", s.VersionPath(f, e));
    }

    [Fact]
    public void Restore_and_copies_write_the_original_bytes()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(Path.Combine(_root, "work", "lab1.xmcd"));
        var bytes = Fixtures.Bytes(BigWorksheet("a"));
        var e = s.Add(f, bytes, VersionKind.UserSave, _validator.ValidateBytes(bytes, ".xmcd"))!;
        var restore = new RestoreService(s, _validator, Path.Combine(_root, "temp"));

        restore.RestoreToOriginal(f, e);
        Assert.Equal(bytes, File.ReadAllBytes(f.SourcePath));
        Assert.Equal(bytes, File.ReadAllBytes(restore.MakeTempCopy(f, e)));
    }

    [Fact]
    public void Versions_from_before_compression_are_migrated_without_loss()
    {
        var s = new HistoryStore(_root);
        var f = s.Track(@"C:\hw\lab1.xmcd");
        var texts = new[] { BigWorksheet("a"), BigWorksheet("b") };
        var t0 = DateTimeOffset.Now;
        for (var i = 0; i < texts.Length; i++)
        {
            var b = Fixtures.Bytes(texts[i]);
            s.Add(f, b, VersionKind.UserSave, _validator.ValidateBytes(b, ".xmcd"), time: t0.AddSeconds(i));
        }
        // Turn them into what an older build wrote: plain files, index lines without the compression fields.
        var index = Path.Combine(f.Directory, "index.jsonl");
        foreach (var e in s.ListVersions(f))
        {
            var gz = s.VersionPath(f, e);
            File.WriteAllBytes(gz[..^3], s.ReadVersion(f, e));
            File.Delete(gz);
        }
        File.WriteAllLines(index, File.ReadAllLines(index).Select(l =>
            l.Replace("\"compressed\":true,", "").Replace(",\"compressed\":true", "")));
        Assert.All(s.ListVersions(f), e => Assert.False(e.Compressed));

        var (n, saved) = s.CompressExisting();

        Assert.Equal(2, n);
        Assert.True(saved > 0);
        var after = s.ListVersions(f);
        Assert.Equal(2, after.Count);
        Assert.All(after, e => Assert.True(e.Compressed));
        Assert.Equal(texts.Reverse(), after.Select(e => Encoding.UTF8.GetString(s.ReadVersion(f, e))));
        Assert.Empty(Directory.GetFiles(Path.Combine(f.Directory, "versions"), "*.xmcd"));
        Assert.Equal((0, 0L), s.CompressExisting()); // nothing left to do
    }
}
