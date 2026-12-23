using System.Text;
using System.Xml.Linq;

namespace MathcadVCS.Core;

/// <summary>
/// A made-up history to look around in, for someone who has no worksheets yet or no Mathcad: a few versions of the reader
/// page's sample sheet, from first draft to finished. It has no file of its own, so nothing can be restored from it.
/// </summary>
public static class SampleHistory
{
    public const string Name = "RC filter (sample).xmcd";

    private static readonly XNamespace Ws = "http://schemas.mathsoft.com/worksheet30", Ml = "http://schemas.mathsoft.com/math30";

    public static bool IsSample(TrackedFile file) => file.SourcePath == Name;

    /// <summary>Adds the sample to the store, unless it is there already.</summary>
    /// <param name="now">The versions are dated in the days before this.</param>
    public static TrackedFile Add(HistoryStore store, WorksheetValidator validator, DateTimeOffset now)
    {
        var file = store.Track(Name);
        if (store.Latest(file) is not null) return file;

        VersionEntry Version(XDocument sheet, VersionKind kind, TimeSpan ago, string? note = null, string[]? errors = null)
        {
            var bytes = new UTF8Encoding(false).GetBytes(WorksheetDigest.Stamp($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n{sheet.ToString(SaveOptions.DisableFormatting)}"));
            return store.Add(file, bytes, kind, validator.ValidateBytes(bytes, ".xmcd"), errors, note, now - ago, force: true)!;
        }

        // Region numbers are those in web/index.html.
        var draft = Sheet(keep: id => id <= 7);
        Number(draft, 5).Value = "10";                   // C := 10 nF gives a cutoff ten times too high
        Number(draft, 7).Value = "9947.18394324346";
        Version(draft, VersionKind.Baseline, new(3, 2, 10, 0));
        Version(Sheet(keep: id => id <= 10), VersionKind.AutoSnapshot, new(3, 1, 45, 0));
        Version(Sheet(keep: id => id <= 20), VersionKind.UserSave, new(2, 4, 0, 0));
        Version(Sheet(keep: _ => true), VersionKind.LiveExtract, new(1, 3, 20, 0),
            "Taken because an equation error appeared.", ["Region at (387, 648): undefined variable: R.load"]);

        var finished = Sheet(keep: _ => true);
        var power = Region(finished, 21).Element(Ws + "math")!;
        power.Attribute("error")!.Remove();
        var load = power.Descendants(Ml + "id").Single(e => (string?)e.Attribute("subscript") == "load");
        load.Attribute("subscript")!.Remove();           // P := V.rms^2 / R
        var done = Version(finished, VersionKind.UserSave, new(1, 3, 5, 0));
        store.Annotate(file, done.Id, "Submitted", pinned: true);
        return file;
    }

    private static XDocument Sheet(Func<int, bool> keep)
    {
        var sheet = XDocument.Parse(WebReader.SampleSheet(), LoadOptions.PreserveWhitespace);
        sheet.Root!.Element(Ws + "regions")!.Elements(Ws + "region").Where(r => !keep((int)r.Attribute("region-id")!)).Remove();
        return sheet;
    }

    private static XElement Region(XDocument sheet, int id) =>
        sheet.Descendants(Ws + "region").Single(r => (int)r.Attribute("region-id")! == id);

    private static XElement Number(XDocument sheet, int region) => Region(sheet, region).Descendants(Ml + "real").First();
}
