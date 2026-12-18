using System.Runtime.InteropServices;
using MathcadVCS.App.Com;
using MathcadVCS.Core;

namespace MathcadVCS.App.Services;

internal sealed record CorruptSaveEvent(TrackedFile File, VersionEntry Bad, VersionEntry? LastGood);
internal sealed record UnsavedWorkEvent(TrackedFile File, VersionEntry Snapshot);
internal sealed record RegionErrorsEvent(TrackedFile File, IReadOnlyList<string> Errors);

/// <summary>
/// The poll loop. Runs on its own STA thread because Mathcad's COM server must be called from a single apartment
/// and calls can block while Mathcad is busy; keeping them off the UI thread keeps the tray responsive.
///
/// Each poll, for every open worksheet:
///  1. If the file on disk changed (the user saved), store it as a UserSave and validate it; alert on corruption.
///  2. If the sheet has unsaved changes and the auto-snapshot interval has passed, SaveAs a copy into history.
///  3. Remember when our SaveAs cleared Mathcad's "needs save" flag; if the sheet is then closed without the user
///     saving or editing again, the only copy of that work is ours, so raise <see cref="UnsavedWorkOnClose"/>.
/// </summary>
internal sealed class SnapshotService : IDisposable
{
    private readonly HistoryStore _store;
    private readonly WorksheetValidator _validator;
    private readonly AppSettings _settings;
    private readonly Dictionary<string, SheetState> _sheets = new(StringComparer.OrdinalIgnoreCase);
    private readonly AutoResetEvent _wake = new(false);
    private readonly string _stagingDir;
    private Thread? _thread;
    private volatile bool _stopping;
    private volatile bool _snapshotRequested;
    private volatile IReadOnlyList<string> _openPaths = [];

    public event Action<string>? StatusChanged;
    public event Action<TrackedFile, VersionEntry>? SnapshotStored;
    public event Action<CorruptSaveEvent>? CorruptSaveDetected;
    public event Action<UnsavedWorkEvent>? UnsavedWorkOnClose;
    public event Action<RegionErrorsEvent>? RegionErrorsChanged;

    public SnapshotService(HistoryStore store, WorksheetValidator validator, AppSettings settings)
    {
        _store = store;
        _validator = validator;
        _settings = settings;
        _stagingDir = Path.Combine(store.Root, "_staging");
    }

    /// <summary>Full paths of worksheets currently open in Mathcad (updated each poll).</summary>
    public IReadOnlyList<string> OpenPaths => _openPaths;

    public string Status { get; private set; } = "Starting…";

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "MathcadVCS poll" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public void RequestSnapshotNow()
    {
        _snapshotRequested = true;
        _wake.Set();
    }

    public void PollNow() => _wake.Set();

    private void Run()
    {
        ComNative.RegisterBusyFilter(TimeSpan.FromSeconds(5));
        using var bridge = new MathcadBridge();
        Directory.CreateDirectory(_stagingDir);
        CleanStaging();
        Log.Info("Poll loop started");
        while (!_stopping)
        {
            try { Poll(bridge); }
            catch (COMException ex)
            {
                // Typically RPC_E_CALL_REJECTED (Mathcad busy / modal dialog) or a disconnected server. Try again next poll.
                SetStatus(ex.HResult == unchecked((int)0x80010001) ? "Mathcad is busy; will retry" : $"Mathcad not responding ({ex.HResult:X8})");
                Log.Warn($"Poll COM error {ex.HResult:X8}: {ex.Message}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                SetStatus($"Error: {ex.Message}");
                Log.Error("Poll failed", ex);
            }
            _wake.WaitOne(TimeSpan.FromSeconds(_settings.PollSeconds)); // STA wait pumps COM messages
        }
        Log.Info("Poll loop stopped");
    }

    private void Poll(MathcadBridge bridge)
    {
        var manual = _snapshotRequested;
        _snapshotRequested = false;

        if (!bridge.TryAttach())
        {
            if (_sheets.Count > 0) HandleClosed(_sheets.Keys.ToList(), "Mathcad closed");
            _openPaths = [];
            SetStatus("Waiting for Mathcad 15…");
            return;
        }

        var open = bridge.ListWorksheets();
        _openPaths = open.Where(w => !w.IsUntitled).Select(w => w.FullName).ToList();
        var now = DateTimeOffset.Now;
        var newKeys = new List<string>();

        foreach (var ws in open)
        {
            if (!_sheets.TryGetValue(ws.Key, out var st))
            {
                newKeys.Add(ws.Key);
                st = new SheetState(_store.Track(ws.Key));
                _sheets[ws.Key] = st;
                if (!ws.IsUntitled) CaptureDisk(st, ws.FullName, VersionKind.Baseline);
                Log.Info($"Tracking {ws.Key}");
            }
            st.LastSeenName = ws.Name;

            // 1. Did the user save since last poll?
            if (!ws.IsUntitled) CaptureDisk(st, ws.FullName, VersionKind.UserSave);

            // 2. Unsaved edits after our snapshot mean Mathcad's own close prompt is active again.
            if (ws.NeedsSave) st.PendingSnapshot = null;

            // 3. Auto/manual snapshot.
            var due = ws.NeedsSave && !_settings.AutoSnapshotPaused &&
                      (st.LastSnapshotAt is null || now - st.LastSnapshotAt >= TimeSpan.FromSeconds(_settings.AutoSnapshotSeconds));
            if (manual || due) TakeSnapshot(bridge, ws, st, manual ? VersionKind.ManualSnapshot : VersionKind.AutoSnapshot);

            Marshal.ReleaseComObject(ws.Handle);
        }

        var gone = _sheets.Keys.Where(k => !open.Any(w => string.Equals(w.Key, k, StringComparison.OrdinalIgnoreCase))).ToList();
        if (gone.Count > 0) HandleClosed(gone, "closed", renamedTo: newKeys);

        var dirty = open.Count(w => w.NeedsSave);
        SetStatus(_settings.AutoSnapshotPaused
            ? $"Paused · {open.Count} open"
            : $"Watching {open.Count} worksheet{(open.Count == 1 ? "" : "s")}" + (dirty > 0 ? $" · {dirty} unsaved" : ""));
    }

    private void TakeSnapshot(MathcadBridge bridge, OpenWorksheet ws, SheetState st, VersionKind kind)
    {
        List<string> regionErrors;
        try { regionErrors = bridge.FindRegionErrors(ws, TimeSpan.FromSeconds(3)); }
        catch (COMException ex) { regionErrors = []; Log.Warn($"Region scan failed for {ws.Key}: {ex.Message}"); }

        var errorsKey = string.Join("\n", regionErrors);
        if (errorsKey != st.LastRegionErrors)
        {
            st.LastRegionErrors = errorsKey;
            if (regionErrors.Count > 0) RegionErrorsChanged?.Invoke(new RegionErrorsEvent(st.File, regionErrors));
        }

        var ext = ws.IsUntitled ? ".xmcd" : Path.GetExtension(ws.FullName).ToLowerInvariant();
        if (ext is not (".xmcd" or ".xmcdz")) ext = ".xmcd"; // legacy .mcd sheets are snapshotted in XML form
        var staging = Path.Combine(_stagingDir, $"{Guid.NewGuid():N}{ext}");
        var wasDirty = ws.NeedsSave;
        try
        {
            bridge.SaveCopy(ws, staging);
            var bytes = WorksheetValidator.ReadShared(staging);
            var validation = _validator.ValidateBytes(bytes, ext);
            var entry = _store.Add(st.File, bytes, kind, validation, regionErrors,
                note: ext != Path.GetExtension(st.File.SourcePath).ToLowerInvariant() && !ws.IsUntitled ? "Snapshot saved as .xmcd" : null,
                force: kind == VersionKind.ManualSnapshot);
            st.LastSnapshotAt = DateTimeOffset.Now;
            // Mathcad cleared its dirty flag during SaveAs; remember that our copy is the only one with these edits.
            if (wasDirty) st.PendingSnapshot = entry ?? _store.Latest(st.File);
            if (entry is not null)
            {
                Log.Info($"{kind} {ws.Key} -> {entry.Id} ({entry.Status}, {regionErrors.Count} region errors)");
                SnapshotStored?.Invoke(st.File, entry);
                if (!entry.IsGood) Log.Warn($"Snapshot of {ws.Key} did not validate: {validation.Summary}");
            }
        }
        finally
        {
            try { File.Delete(staging); } catch (IOException) { }
        }
    }

    /// <summary>Stores the on-disk file if it changed since we last looked. Waits for the write to settle first.</summary>
    private void CaptureDisk(SheetState st, string path, VersionKind kind)
    {
        FileInfo fi = new(path);
        if (!fi.Exists) return;
        var stamp = (fi.LastWriteTimeUtc, fi.Length);
        if (st.DiskStamp == stamp) return;

        // Mathcad may still be writing; require two identical reads 300 ms apart.
        Thread.Sleep(300);
        fi.Refresh();
        if ((fi.LastWriteTimeUtc, fi.Length) != stamp) return; // still changing; next poll will catch it
        byte[] bytes;
        try { bytes = WorksheetValidator.ReadShared(path); }
        catch (IOException ex) { Log.Warn($"Could not read {path}: {ex.Message}"); return; }

        var firstLook = st.DiskStamp is null;
        st.DiskStamp = stamp;
        var validation = _validator.ValidateBytes(bytes, Path.GetExtension(path));
        var entry = _store.Add(st.File, bytes, kind, validation);
        if (!firstLook) st.PendingSnapshot = null; // the user saved; their file is current
        if (entry is null) return;
        Log.Info($"{kind} {path} -> {entry.Id} ({entry.Status})");
        SnapshotStored?.Invoke(st.File, entry);
        if (validation.Status == ValidationStatus.Unsupported) return;
        var earlier = _store.ListVersions(st.File).Where(v => v.Id != entry.Id).ToList();
        // A digest mismatch alone is normal for some files, but if this file's previous version on disk carried a
        // correct digest, Mathcad wrote this one and got it wrong, which is a strong sign of a damaged save.
        var digestBroke = validation.Status == ValidationStatus.DigestMismatch && kind == VersionKind.UserSave &&
                          earlier.FirstOrDefault(v => v.Kind is VersionKind.UserSave or VersionKind.Baseline)?.Status == ValidationStatus.Valid;
        if (!entry.IsGood || digestBroke)
        {
            var lastGood = earlier.FirstOrDefault(v => v.Status is ValidationStatus.Valid or ValidationStatus.NoDigest);
            CorruptSaveDetected?.Invoke(new CorruptSaveEvent(st.File, entry, lastGood));
        }
    }

    /// <param name="renamedTo">Sheets that appeared in the same poll. An untitled sheet that vanishes while one appears
    /// was most likely just saved under a name, not closed.</param>
    private void HandleClosed(List<string> keys, string why, IReadOnlyCollection<string>? renamedTo = null)
    {
        foreach (var key in keys)
        {
            var st = _sheets[key];
            _sheets.Remove(key);
            if (RestoreService.IsUntitled(key))
            {
                if (st.PendingSnapshot is { } untitledSnap && renamedTo is not { Count: > 0 })
                    UnsavedWorkOnClose?.Invoke(new UnsavedWorkEvent(st.File, untitledSnap));
                continue;
            }
            // Save-on-close writes the file just before the sheet disappears.
            CaptureDisk(st, key, VersionKind.UserSave);
            if (st.PendingSnapshot is { } snap)
            {
                Log.Warn($"{key} {why} with work that exists only in snapshot {snap.Id}");
                UnsavedWorkOnClose?.Invoke(new UnsavedWorkEvent(st.File, snap));
            }
            else Log.Info($"{key} {why}");
        }
    }

    private void CleanStaging()
    {
        foreach (var f in Directory.EnumerateFiles(_stagingDir))
        {
            try { File.Delete(f); } catch (IOException) { }
        }
    }

    private void SetStatus(string s)
    {
        if (s == Status) return;
        Status = s;
        StatusChanged?.Invoke(s);
    }

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        _thread?.Join(TimeSpan.FromSeconds(10));
        _wake.Dispose();
    }

    private sealed class SheetState(TrackedFile file)
    {
        public TrackedFile File { get; } = file;
        public string LastSeenName { get; set; } = "";
        public (DateTime, long)? DiskStamp { get; set; }
        public DateTimeOffset? LastSnapshotAt { get; set; }
        public VersionEntry? PendingSnapshot { get; set; }
        public string LastRegionErrors { get; set; } = "";
    }
}
