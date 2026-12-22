using System.Diagnostics;
using System.Runtime.InteropServices;
using MathcadVCS.Core;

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
/// <para>Mathcad cannot quit while another program holds one of its objects: closing it only hides its window. So call
/// <see cref="Detach"/> after each round of work.</para>
/// </summary>
internal sealed class MathcadBridge : IDisposable
{
    private readonly List<object> _held = []; // every Mathcad object we were given and have not released yet
    private dynamic? _app;
    private Process? _process;

    /// <summary>True while a Mathcad process exists, even if it is not answering automation calls.</summary>
    public static bool IsMathcadRunning => Process.GetProcessesByName("mathcad").Length > 0;

    /// <summary>
    /// The Mathcad process we last attached to, with its handle held open so its exit code can still be read after it
    /// ends (used to tell a crash from a normal exit).
    /// </summary>
    public Process? AttachedProcess => _process;

    /// <summary>Exit code of the last attached Mathcad once it has ended, or null if unknown or still running.</summary>
    public int? TakeExitCode()
    {
        var p = _process;
        _process = null;
        if (p is null) return null;
        try { return p.WaitForExit(2000) ? p.ExitCode : null; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
        finally { p.Dispose(); }
    }

    /// <summary>Attaches to the running Mathcad, if any, until <see cref="Detach"/>. Never launches Mathcad.</summary>
    public bool TryAttach()
    {
        Detach();
        // GetActiveObject would also succeed while Mathcad is starting/closing; require the process to exist.
        var procs = Process.GetProcessesByName("mathcad");
        if (procs.Length == 0) return false;
        var obj = ComNative.TryGetActiveObject("Mathcad.Application");
        if (obj is null) return false;
        _app = Hold(obj);
        try { _ = _app.Version; }
        catch (COMException) { Detach(); return false; }
        if (_process is null || _process.HasExited || procs.All(p => p.Id != _process.Id))
        {
            _process?.Dispose();
            _process = procs[0];
            try { _ = _process.SafeHandle; } // open the handle now; it is needed for the exit code later
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        foreach (var p in procs) if (!ReferenceEquals(p, _process)) p.Dispose();
        return true;
    }

    public List<OpenWorksheet> ListWorksheets()
    {
        var result = new List<OpenWorksheet>();
        if (_app is null) return result;
        dynamic sheets = Hold(_app.Worksheets);
        int count = sheets.Count;
        for (var i = 0; i < count; i++)
        {
            dynamic ws = Hold(sheets.Item(i));
            string name = ws.Name ?? "";
            string full = ws.FullName ?? "";
            bool dirty = ws.NeedsSave;
            result.Add(new OpenWorksheet(name, full, dirty, ws));
        }
        return result;
    }

    /// <summary>
    /// Writes the worksheet's in-memory state to <paramref name="targetPath"/>. Mathcad then thinks the sheet is saved and
    /// would ignore Ctrl+S and close it without asking, so if it had unsaved changes it is marked as unsaved again.
    /// </summary>
    /// <returns>False if the sheet had unsaved changes but could not be marked as unsaved again.</returns>
    public bool SaveCopy(OpenWorksheet ws, string targetPath)
    {
        var format = string.Equals(Path.GetExtension(targetPath), ".xmcdz", StringComparison.OrdinalIgnoreCase)
            ? MCFileFormat.Xmcdz : MCFileFormat.Xmcd;
        dynamic handle = ws.Handle;
        var wasDirty = ws.NeedsSave || (bool)handle.NeedsSave; // it may have been edited since it was listed
        var marked = true;
        try { handle.SaveAs(targetPath, format); }
        finally { if (wasDirty) marked = MarkUnsaved(ws); }
        return marked;
    }

    /// <summary>Makes Mathcad treat the sheet as having unsaved changes. Returns false if it can't be done now.</summary>
    public bool MarkUnsaved(OpenWorksheet ws)
    {
        try
        {
            ((IWorksheetPrivate)ws.Handle).IsModified = 1;
            return (bool)((dynamic)ws.Handle).NeedsSave;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Warn($"Could not mark {ws.Key} as unsaved again: {ex.Message.Trim()}");
            return false;
        }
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
        dynamic regions = Hold(handle.Regions);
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
                        errors.Add($"Region at ({region.X}, {region.Y}): {RegionErrorText.Format(math.ErrorMsg)}");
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

    /// <summary>
    /// Reads every math region's position and expression XML from the open worksheet, without saving it.
    /// Throws <see cref="TimeoutException"/> if the sheet is too large to read within <paramref name="budget"/>, since a
    /// partial read would silently drop equations.
    /// </summary>
    public List<LiveMathRegion> ReadMathRegions(OpenWorksheet ws, TimeSpan budget)
    {
        var result = new List<LiveMathRegion>();
        var sw = Stopwatch.StartNew();
        dynamic handle = ws.Handle;
        dynamic regions = Hold(handle.Regions);
        int count = regions.Count;
        for (var i = 0; i < count; i++)
        {
            if (sw.Elapsed > budget) throw new TimeoutException($"Reading {count} regions took longer than {budget.TotalSeconds:0}s.");
            object item = regions.Item(i);
            try
            {
                if (item is not IMathcadRegion2 region || region.Type != MCRegionType.Math) continue;
                var math = region.MathInterface;
                if (math is null) continue;
                try
                {
                    var xml = math.XML;
                    if (!string.IsNullOrWhiteSpace(xml)) result.Add(new LiveMathRegion(region.X, region.Y, xml));
                }
                finally { Marshal.ReleaseComObject(math); }
            }
            finally { if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); }
        }
        return result;
    }

    private object Hold(object comObject)
    {
        _held.Add(comObject);
        return comObject;
    }

    /// <summary>Lets go of Mathcad, so that it can quit. Worksheets listed before this can no longer be used.</summary>
    public void Detach()
    {
        _app = null;
        foreach (var o in _held)
        {
            try { if (Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException) { } // Mathcad is gone already
        }
        _held.Clear();
    }

    public void Dispose()
    {
        Detach();
        _process?.Dispose();
        _process = null;
    }
}
