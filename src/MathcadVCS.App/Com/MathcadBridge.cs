using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MathcadVCS.App.Com;

/// <summary>A worksheet open in Mathcad, as seen on one poll. <see cref="Handle"/> is the live COM object.</summary>
internal sealed record OpenWorksheet(string Name, string FullName, bool NeedsSave, object Handle)
{
    public bool IsUntitled => string.IsNullOrEmpty(FullName);
    /// <summary>Stable identity across polls: the file path, or the window name for never-saved sheets.</summary>
    public string Key => IsUntitled ? Name : FullName;
}

/// <summary>
/// Talks to a running Mathcad 15 through its COM automation server. All calls must happen on one STA thread
/// (see <see cref="Services.SnapshotService"/>). Nothing here modifies a user's file: snapshots are written with
/// Worksheet.SaveAs to a path we own, which Mathcad 15 performs as "save a copy" (verified: the document keeps its
/// original path and the original file is untouched).
/// </summary>
internal sealed class MathcadBridge : IDisposable
{
    private dynamic? _app;

    public bool IsAttached => _app is not null;
    public string? Version { get; private set; }

    /// <summary>Attaches to the running Mathcad, if any. Never launches Mathcad.</summary>
    public bool TryAttach()
    {
        if (_app is not null)
        {
            try { _ = _app.Version; return true; }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException) { Release(); }
        }
        // GetActiveObject would also succeed while Mathcad is starting/closing; require the process to exist.
        if (Process.GetProcessesByName("mathcad").Length == 0) return false;
        var obj = ComNative.TryGetActiveObject("Mathcad.Application");
        if (obj is null) return false;
        _app = obj;
        try { Version = (string)_app.Version; }
        catch (COMException) { Release(); return false; }
        return true;
    }

    public List<OpenWorksheet> ListWorksheets()
    {
        var result = new List<OpenWorksheet>();
        if (_app is null) return result;
        dynamic sheets = _app.Worksheets;
        int count = sheets.Count;
        for (var i = 0; i < count; i++)
        {
            dynamic ws = sheets.Item(i);
            string name = ws.Name ?? "";
            string full = ws.FullName ?? "";
            bool dirty = ws.NeedsSave;
            result.Add(new OpenWorksheet(name, full, dirty, ws));
        }
        return result;
    }

    /// <summary>
    /// Writes the worksheet's in-memory state to <paramref name="targetPath"/>.
    /// Side effect (a Mathcad quirk, not avoidable through the API): Mathcad clears the sheet's "needs save" flag.
    /// </summary>
    public void SaveCopy(OpenWorksheet ws, string targetPath)
    {
        var format = string.Equals(Path.GetExtension(targetPath), ".xmcdz", StringComparison.OrdinalIgnoreCase)
            ? MCFileFormat.Xmcdz : MCFileFormat.Xmcd;
        dynamic handle = ws.Handle;
        handle.SaveAs(targetPath, format);
    }

    /// <summary>
    /// Lists math regions Mathcad currently flags as errored. Stops early after <paramref name="budget"/>
    /// so a very large sheet cannot stall the poll loop.
    /// </summary>
    public List<string> FindRegionErrors(OpenWorksheet ws, TimeSpan budget)
    {
        var errors = new List<string>();
        var sw = Stopwatch.StartNew();
        dynamic handle = ws.Handle;
        dynamic regions = handle.Regions;
        int count = regions.Count;
        for (var i = 0; i < count && sw.Elapsed < budget; i++)
        {
            object item = regions.Item(i);
            try
            {
                if (item is not IMathcadRegion2 region || region.Type != MCRegionType.Math) continue;
                var math = region.MathInterface;
                if (math is null) continue;
                try
                {
                    if (math.HasError)
                    {
                        var msg = math.ErrorMsg;
                        errors.Add($"Region at ({region.X}, {region.Y}): {(string.IsNullOrWhiteSpace(msg) ? "error" : msg)}");
                    }
                }
                finally { Marshal.ReleaseComObject(math); }
            }
            catch (COMException) { /* one odd region should not abort the scan */ }
            finally { if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); }
        }
        if (sw.Elapsed >= budget) errors.Add($"(error scan stopped after {budget.TotalSeconds:0}s; sheet has {count} regions)");
        return errors;
    }

    private void Release()
    {
        if (_app is not null && Marshal.IsComObject(_app))
        {
            try { Marshal.ReleaseComObject(_app); } catch (Exception) { }
        }
        _app = null;
        Version = null;
    }

    public void Dispose() => Release();
}
