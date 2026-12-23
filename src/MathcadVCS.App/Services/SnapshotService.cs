using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using MathcadVCS.App.Com;
using MathcadVCS.Core;

namespace MathcadVCS.App.Services;

internal sealed record CorruptSaveEvent(TrackedFile File, VersionEntry Bad, VersionEntry? LastGood);
internal sealed record UnsavedWorkEvent(TrackedFile File, VersionEntry Snapshot);

/// <summary>New equation errors appeared in an open sheet. <paramref name="Backup"/> is the snapshot taken because of
/// them (null when snapshots are paused or the snapshot failed).</summary>
internal sealed record EquationErrorsEvent(TrackedFile File, IReadOnlyList<string> Errors, IReadOnlyList<string> NewErrors, VersionEntry? Backup);

/// <summary>A sheet that was open when Mathcad crashed or stopped responding, with the newest good version we hold.</summary>
internal sealed record RecoverableSheet(TrackedFile File, VersionEntry? Latest, bool HadUnsavedChanges);
internal sealed record CrashEvent(int? ExitCode, IReadOnlyList<RecoverableSheet> Sheets);

/// <summary>
/// The poll loop. Runs on its own STA thread because Mathcad's COM server must be called from a single apartment
/// and calls can block while Mathcad is busy; keeping them off the UI thread keeps the tray responsive.
///
/// Each poll:
///  1. Copy any new file in Mathcad's own autosave folder into history.
///  2. For every open worksheet:
///     a. If the file on disk changed (the user saved), store it as a UserSave and validate it; alert on corruption.
///     b. While the sheet is being edited, scan it for equation errors. New errors trigger an immediate save-free
///        snapshot and a warning, because a sheet Mathcad cannot evaluate is the kind that can crash on save.
///     c. If the sheet has unsaved changes and the interval has passed, snapshot it: a saved copy (SaveAs to a private
///        path) normally, a save-free snapshot (live equations merged into the newest stored version) while the sheet
///        has errors, if saving fails, or if the user chose save-free snapshots.
///     d. Our SaveAs clears Mathcad's "needs save" flag, so set it again: otherwise Mathcad ignores Ctrl+S and closes
///        the sheet without asking. If that fails, remember it and keep trying; if the sheet is then closed without the
///        user saving or editing again, the only copy of that work is ours, so raise <see cref="UnsavedWorkOnClose"/>.
///  3. If Mathcad disappears with a non-zero exit code, it crashed: raise <see cref="MathcadCrashed"/> with the newest
///     version of every sheet that was open.
///
/// A separate watchdog thread raises <see cref="MathcadNotResponding"/> when Mathcad's window stops responding for
/// <see cref="HangThreshold"/>. It can't live in the poll loop: a call into a hung Mathcad blocks until Mathcad
/// recovers (verified by suspending Mathcad: one poll took 206 s), so the poll thread would never get to warn.
/// </summary>
internal sealed class SnapshotService : IDisposable
{
    private static readonly TimeSpan ScanAfterActivity = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ErrorSnapshotSpacing = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HangThreshold = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(2);
    /// <summary>Between checks while Mathcad is unresponsive; each such check already takes about 5 s.</summary>
    private static readonly TimeSpan WatchIntervalWhileHung = TimeSpan.FromMilliseconds(500);

    private readonly HistoryStore _store;
    private readonly WorksheetValidator _validator;
    private readonly AppSettings _settings;
    private readonly Dictionary<string, SheetState> _sheets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime, long)> _autosaveSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly AutoResetEvent _wake = new(false);
    private readonly string _stagingDir;
    private Thread? _thread;
    private volatile bool _stopping;
    private volatile bool _snapshotRequested;
    private volatile IReadOnlyList<string> _openPaths = [];
    private readonly HangTracker _hang = new(HangThreshold);
    private readonly ManualResetEvent _stopped = new(false);
    private readonly object _statusGate = new();
    private Thread? _watchdog;
    /// <summary>Mathcad's process id as of the last poll (0: not attached); read by the watchdog.</summary>
    private volatile int _mathcadPid;
    /// <summary>The open sheets as of the last poll, for the watchdog's warning; replaced, never mutated.</summary>
    private volatile IReadOnlyList<(TrackedFile File, bool Unsaved)> _sheetsForWatchdog = [];

    public event Action<string>? StatusChanged;
    public event Action<TrackedFile, VersionEntry>? SnapshotStored;
    public event Action<CorruptSaveEvent>? CorruptSaveDetected;
    public event Action<UnsavedWorkEvent>? UnsavedWorkOnClose;
    public event Action<EquationErrorsEvent>? EquationErrorsFound;
    public event Action<CrashEvent>? MathcadCrashed;
    public event Action<IReadOnlyList<RecoverableSheet>>? MathcadNotResponding;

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
        _watchdog = new Thread(Watch) { IsBackground = true, Name = "MathcadVCS hang watchdog" };
        _watchdog.Start();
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
            try
            {
                Poll(bridge);
            }
            catch (COMException ex)
            {
                // Typically RPC_E_CALL_REJECTED (Mathcad busy / modal dialog) or a disconnected server. Try again next poll.
                Log.Warn($"Poll COM error {ex.HResult:X8}: {ex.Message}");
                if (MathcadBridge.IsMathcadRunning) NoteBusy();
                else SetStatus($"Mathcad not responding ({ex.HResult:X8})");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                SetStatus($"Error: {ex.Message}");
                Log.Error("Poll failed", ex);
            }
            finally { bridge.Detach(); } // or Mathcad could not quit
            PublishForWatchdog(bridge);
            _wake.WaitOne(TimeSpan.FromSeconds(_settings.PollSeconds)); // STA wait pumps COM messages
        }
        Log.Info("Poll loop stopped");
    }

    private void Poll(MathcadBridge bridge)
    {
        var manual = _snapshotRequested;
        _snapshotRequested = false;

        HarvestAutosaves();

        if (!bridge.TryAttach())
        {
            if (MathcadBridge.IsMathcadRunning)
            {
                // Starting up, showing a modal dialog, or hung. Keep tracking the open sheets either way.
                if (_sheets.Count > 0) NoteBusy();
                else SetStatus("Waiting for Mathcad 15…");
                return;
            }
            var exitCode = bridge.TakeExitCode();
            if (_sheets.Count > 0) HandleMathcadExit(exitCode);
            _openPaths = [];
            SetStatus(MathcadLauncher.FindExe(_settings) is null ? "Mathcad 15 not found" : "Waiting for Mathcad 15…");
            return;
        }

        var open = bridge.ListWorksheets();
        _openPaths = open.Where(w => !w.IsUntitled).Select(w => w.FullName).ToList();
        var now = DateTimeOffset.Now;
        var newKeys = new List<string>();

        foreach (var ws in open) PollSheet(bridge, ws, manual, now, newKeys);

        var gone = _sheets.Keys.Where(k => !open.Any(w => string.Equals(w.Key, k, StringComparison.OrdinalIgnoreCase))).ToList();
        if (gone.Count > 0)
        {
            JoinFirstSaves(gone, newKeys);
            HandleClosed(gone, "closed", renamedTo: newKeys);
        }

        var dirty = open.Count(w => w.NeedsSave);
        var withErrors = _sheets.Values.Count(s => s.CurrentErrors.Any(IsRealError));
        SetStatus(_settings.AutoSnapshotPaused
            ? $"Paused · {open.Count} open"
            : $"Watching {open.Count} worksheet{(open.Count == 1 ? "" : "s")}" +
              (dirty > 0 ? $" · {dirty} unsaved" : "") +
              (withErrors > 0 ? $" · {withErrors} with equation errors" : ""));
    }

    private void PollSheet(MathcadBridge bridge, OpenWorksheet ws, bool manual, DateTimeOffset now, List<string> newKeys)
    {
        if (!_sheets.TryGetValue(ws.Key, out var st))
        {
            newKeys.Add(ws.Key);
            TrackedFile file;
            if (ws.IsUntitled) file = _store.TrackUntitled(ws.Key, now);
            else
            {
                (file, var movedFrom) = _store.TrackOpened(ws.FullName, _sheets.Keys);
                if (movedFrom is not null) Log.Info($"{ws.FullName} was renamed or moved from {movedFrom}; its history follows it");
                else if (file.CopiedFrom is not null) Log.Info($"{ws.FullName} is a copy of {file.CopiedFrom}");
            }
            st = new SheetState(file) { FirstSeen = now, ScanUntil = now + ScanAfterActivity };
            _sheets[ws.Key] = st;
            if (!ws.IsUntitled) CaptureDisk(st, ws.FullName, VersionKind.Baseline, ws.NeedsSave);
            Log.Info($"Tracking {ws.Key}");
        }
        st.LastSeenName = ws.Name;

        // a. Did the user save since last poll?
        if (!ws.IsUntitled) CaptureDisk(st, ws.FullName, VersionKind.UserSave);

        // Our last snapshot left the sheet looking saved. Until that is put right, Ctrl+S does nothing.
        if (st.PendingSnapshot is not null && !ws.NeedsSave && bridge.MarkUnsaved(ws)) ws = ws with { NeedsSave = true };

        // Mathcad knows about the unsaved changes, so its own close prompt is active.
        if (ws.NeedsSave)
        {
            st.PendingSnapshot = null;
            if (!IdleSinceSnapshot(st, now)) st.ScanUntil = now + ScanAfterActivity;
        }
        st.LastNeedsSave = ws.NeedsSave;

        // b. Equation errors. Mathcad flags a region only after evaluating it, so keep scanning for a while after
        // every edit or snapshot rather than only at snapshot time.
        List<string>? errors = null;
        List<string> newErrors = [];
        if (now < st.ScanUntil) (errors, newErrors) = ScanErrors(bridge, ws, st, TimeSpan.FromSeconds(2));

        // c. Snapshot: on request, on schedule, or right away when new errors appear.
        var paused = _settings.AutoSnapshotPaused;
        var due = ws.NeedsSave && !paused && !IdleSinceSnapshot(st, now) &&
                  (st.LastSnapshotAt is null || now - st.LastSnapshotAt >= TimeSpan.FromSeconds(_settings.AutoSnapshotSeconds));
        var forErrors = newErrors.Count > 0 && !paused &&
                        (st.LastErrorSnapshotAt is null || now - st.LastErrorSnapshotAt >= ErrorSnapshotSpacing);
        VersionEntry? taken = null;
        if (manual || due || forErrors)
        {
            var reason = manual ? "Snapshot requested from the tray menu. " : !due ? "Taken because an equation error appeared. " : null;
            taken = TakeSnapshot(bridge, ws, st, manual ? VersionKind.ManualSnapshot : VersionKind.AutoSnapshot, errors, reason);
            if (forErrors) st.LastErrorSnapshotAt = now;
        }

        if (newErrors.Count > 0 && errors is not null)
            EquationErrorsFound?.Invoke(new EquationErrorsEvent(st.File, errors, newErrors, taken));
    }

    /// <summary>
    /// Whether nothing can have changed since the last snapshot: it was the same as the one before it, and nobody has
    /// touched the keyboard or mouse since. A sheet stays unsaved until the user saves it, so without this one left open
    /// overnight would be copied over and over.
    /// </summary>
    private static bool IdleSinceSnapshot(SheetState st, DateTimeOffset now) =>
        st.LastCopyWasSame && st.LastSnapshotAt is { } at && now - ComNative.SinceLastInput() < at;

    private (List<string> Errors, List<string> New) ScanErrors(MathcadBridge bridge, OpenWorksheet ws, SheetState st, TimeSpan budget)
    {
        List<string> errors;
        try { errors = bridge.FindRegionErrors(ws, budget); }
        catch (COMException ex)
        {
            Log.Warn($"Region scan failed for {ws.Key}: {ex.Message}");
            return (st.CurrentErrors, []);
        }
        // Compare by message, not position, so inserting lines above an erroring equation does not count as new.
        var before = st.CurrentErrors.Where(IsRealError).Select(ErrorMessage).ToList();
        var fresh = new List<string>();
        foreach (var e in errors.Where(IsRealError))
        {
            var msg = ErrorMessage(e);
            if (!before.Remove(msg)) fresh.Add(e);
        }
        st.CurrentErrors = errors;
        if (fresh.Count > 0) Log.Info($"New equation errors in {ws.Key}: {string.Join("; ", fresh)}");
        return (errors, fresh);
    }

    private static bool IsRealError(string e) => !e.StartsWith('(');
    private static string ErrorMessage(string e) => e.IndexOf("): ", StringComparison.Ordinal) is var i and >= 0 ? e[(i + 3)..] : e;

    /// <returns>The version now holding the sheet's state (the new entry, or the existing identical one), or null on failure.</returns>
    private VersionEntry? TakeSnapshot(MathcadBridge bridge, OpenWorksheet ws, SheetState st, VersionKind kind,
        List<string>? errors, string? reason)
    {
        errors ??= ScanErrors(bridge, ws, st, TimeSpan.FromSeconds(3)).Errors;
        var hasErrors = errors.Any(IsRealError);
        var saveFree = _settings.SnapshotMethod == SnapshotMethod.SaveFree ||
                       (_settings.SnapshotMethod == SnapshotMethod.Auto && hasErrors);
        if (!saveFree)
        {
            try { return SaveCopySnapshot(bridge, ws, st, kind, errors, reason); }
            catch (COMException ex)
            {
                Log.Warn($"Saving a copy of {ws.Key} failed ({ex.HResult:X8}: {ex.Message}); taking a save-free snapshot instead");
                reason += $"Saving a copy failed ({ex.Message.Trim()}). ";
            }
        }
        else if (hasErrors && _settings.SnapshotMethod == SnapshotMethod.Auto)
        {
            reason += "Save-free because the sheet has equation errors. ";
        }

        try { return SaveFreeSnapshot(bridge, ws, st, kind, errors, reason); }
        catch (Exception ex) when (ex is COMException or TimeoutException or InvalidDataException or System.Xml.XmlException)
        {
            Log.Warn($"Save-free snapshot of {ws.Key} failed: {ex.Message}");
            return null;
        }
    }

    private VersionEntry? SaveCopySnapshot(MathcadBridge bridge, OpenWorksheet ws, SheetState st, VersionKind kind,
        List<string> errors, string? reason)
    {
        var ext = ws.IsUntitled ? ".xmcd" : Path.GetExtension(ws.FullName).ToLowerInvariant();
        if (ext is not (".xmcd" or ".xmcdz")) ext = ".xmcd"; // legacy .mcd sheets are snapshotted in XML form
        var staging = Path.Combine(_stagingDir, $"{Guid.NewGuid():N}{ext}");
        // Mathcad keeps the copy it wrote last open until it saves again, so deleting it below usually fails.
        CleanStaging();
        try
        {
            var stillUnsaved = bridge.SaveCopy(ws, staging);
            var bytes = WorksheetValidator.ReadShared(staging);
            var validation = _validator.ValidateBytes(bytes, ext);
            var asXml = !ws.IsUntitled && ext != Path.GetExtension(ws.FullName).ToLowerInvariant();
            var entry = _store.Add(st.File, bytes, kind, validation, errors,
                note: Note(reason, asXml ? "Snapshot saved as .xmcd." : null),
                force: kind == VersionKind.ManualSnapshot, extension: ext);
            Stored(st, kind, ws.Key, entry, validation, errors);
            var holding = entry ?? _store.Latest(st.File);
            st.LastCopyWasSame = entry is null;
            // Mathcad thinks the sheet is saved; remember that our copy is the only one with these edits.
            if (!stillUnsaved) st.PendingSnapshot = holding;
            return holding;
        }
        finally
        {
            try { File.Delete(staging); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Snapshot without asking Mathcad to save: reads every equation live and merges them into the newest good stored
    /// version. Leaves Mathcad's unsaved-changes flag alone, so its own close prompt keeps protecting the work.
    /// </summary>
    private VersionEntry? SaveFreeSnapshot(MathcadBridge bridge, OpenWorksheet ws, SheetState st, VersionKind kind,
        List<string> errors, string? reason)
    {
        st.LastCopyWasSame = false;
        var live = bridge.ReadMathRegions(ws, TimeSpan.FromSeconds(15));
        var (baseXml, baseDesc) = PickBase(st.File);
        if (baseXml is null)
        {
            Log.Warn($"Save-free snapshot of {ws.Key} skipped: no stored version or blank template to build on");
            return null;
        }
        var result = LiveExtract.Build(baseXml, live);
        var bytes = new UTF8Encoding(false).GetBytes(result.Text);
        var validation = _validator.ValidateBytes(bytes, ".xmcd");
        var detail = $"Save-free snapshot: {result.Equations} equation(s) read from the open sheet; text, plots and images from {baseDesc}." +
                     (result.Skipped.Count > 0 ? $" {result.Skipped.Count} equation(s) could not be read." : "");
        var entry = _store.Add(st.File, bytes, VersionKind.LiveExtract, validation, errors,
            note: Note(reason, detail), force: kind == VersionKind.ManualSnapshot, extension: ".xmcd");
        foreach (var s in result.Skipped) Log.Warn($"Save-free snapshot of {ws.Key}: skipped {s}");
        Stored(st, VersionKind.LiveExtract, ws.Key, entry, validation, errors);
        return entry ?? _store.Latest(st.File);
    }

    private void Stored(SheetState st, VersionKind kind, string key, VersionEntry? entry, ValidationResult validation, List<string> errors)
    {
        st.LastSnapshotAt = DateTimeOffset.Now;
        st.ScanUntil = st.LastSnapshotAt.Value + ScanAfterActivity; // catch errors Mathcad flags after evaluating
        if (entry is null) return;
        Log.Info($"{kind} {key} -> {entry.Id} ({entry.Status}, {errors.Count(IsRealError)} equation errors)");
        SnapshotStored?.Invoke(st.File, entry);
        if (!entry.IsGood) Log.Warn($"Snapshot of {key} did not validate: {validation.Summary}");
    }

    private static string? Note(string? reason, string? detail)
    {
        var s = ((reason ?? "") + (detail ?? "")).Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>
    /// The newest good stored version that is a real file from Mathcad (not another save-free snapshot, whose non-math
    /// content is its own base's anyway; building on those would make each snapshot differ slightly from the last and
    /// defeat duplicate detection), else Mathcad's blank template.
    /// </summary>
    private (string? Xml, string Description) PickBase(TrackedFile file)
    {
        foreach (var v in _store.ListVersions(file).Where(v => v.IsGood && v.Kind != VersionKind.LiveExtract))
        {
            string? xml;
            try { xml = WorksheetValidator.ReadWorksheetXml(_store.ReadVersion(file, v), Path.GetExtension(v.FileName)); }
            catch (IOException) { continue; }
            if (xml is not null && xml.Contains("schemas.mathsoft.com/worksheet30", StringComparison.Ordinal))
                return (xml, $"the {DescribeKind(v.Kind)} from {v.Time.LocalDateTime:g}");
        }
        if (File.Exists(_settings.BlankTemplatePath))
        {
            try { return (WorksheetValidator.ReadWorksheetXml(File.ReadAllBytes(_settings.BlankTemplatePath), ".xmct"), "a blank worksheet (this sheet was never saved)"); }
            catch (IOException) { }
        }
        return (null, "");
    }

    private static string DescribeKind(VersionKind k) => k switch
    {
        VersionKind.UserSave => "save",
        VersionKind.Baseline => "file as opened",
        VersionKind.PreRestore => "pre-restore copy",
        VersionKind.MathcadAutosave => "Mathcad autosave",
        _ => "snapshot",
    };

    /// <summary>Stores the on-disk file if it changed since we last looked. Waits for the write to settle first.</summary>
    /// <param name="unsavedChanges">For a baseline: the open sheet has changes that aren't in the file.</param>
    private void CaptureDisk(SheetState st, string path, VersionKind kind, bool unsavedChanges = false)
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
        var entry = kind == VersionKind.Baseline
            ? _store.AddBaseline(st.File, bytes, validation, new DateTimeOffset(stamp.LastWriteTimeUtc).ToLocalTime(), unsavedChanges)
            : _store.Add(st.File, bytes, kind, validation);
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

    /// <summary>
    /// Copies new or changed files from Mathcad's autosave folder into the history of the sheet they belong to.
    /// After a crash they may be the freshest copy around.
    /// </summary>
    /// <param name="mathcadGone">Mathcad has exited, so no file can still be being written.</param>
    private void HarvestAutosaves(bool mathcadGone = false)
    {
        var dir = _settings.MathcadAutosaveDir;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var path in files)
        {
            try
            {
                var fi = new FileInfo(path);
                var stamp = (fi.LastWriteTimeUtc, fi.Length);
                if (_autosaveSeen.TryGetValue(path, out var seen) && seen == stamp) continue;
                if (!mathcadGone && DateTime.UtcNow - fi.LastWriteTimeUtc < TimeSpan.FromSeconds(2)) continue; // still being written
                var bytes = WorksheetValidator.ReadShared(path);
                _autosaveSeen[path] = stamp;
                if (bytes.Length == 0) continue;
                var written = new DateTimeOffset(fi.LastWriteTimeUtc).ToLocalTime();
                var tracked = _store.TrackAutosave(path, bytes, written, _sheets.Values.Select(s => (s.File, s.FirstSeen)).ToList());
                var validation = _validator.ValidateBytes(bytes, Path.GetExtension(path));
                var entry = _store.AddAutosave(tracked, bytes, validation, written, Path.GetExtension(path));
                if (entry is null) continue;
                Log.Info($"MathcadAutosave {path} -> {entry.Id} of {tracked.SourcePath} ({entry.Status})");
                SnapshotStored?.Invoke(tracked, entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Could not copy Mathcad autosave file {path}: {ex.Message}");
            }
        }
    }

    private void HandleMathcadExit(int? exitCode)
    {
        if (exitCode is null or 0)
        {
            HandleClosed(_sheets.Keys.ToList(), "Mathcad closed");
            return;
        }

        Log.Warn($"ALERT Mathcad exited with code 0x{exitCode.Value:X8}; treating it as a crash");
        HarvestAutosaves(mathcadGone: true); // first: an autosave may be the newest copy of a sheet
        var sheets = new List<RecoverableSheet>();
        foreach (var (key, st) in _sheets.ToList())
        {
            if (!RestoreService.IsUntitled(key)) CaptureDisk(st, key, VersionKind.UserSave); // a save right before the crash
            sheets.Add(new RecoverableSheet(st.File, _store.LatestGood(st.File), st.LastNeedsSave || st.PendingSnapshot is not null));
        }
        _sheets.Clear();
        MathcadCrashed?.Invoke(new CrashEvent(exitCode, sheets));
    }

    /// <summary>
    /// Mathcad exists but rejected our calls, typically because a modal dialog is open. Whether it is actually hung is
    /// the watchdog's call; don't overwrite its "not responding" status.
    /// </summary>
    private void NoteBusy()
    {
        if (!_hang.IsUnresponsive) SetStatus("Mathcad is busy (a dialog may be open); will retry");
    }

    private void PublishForWatchdog(MathcadBridge bridge)
    {
        int pid;
        try { pid = bridge.AttachedProcess is { HasExited: false } p ? p.Id : 0; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { pid = 0; }
        _mathcadPid = pid;
        _sheetsForWatchdog = _sheets.Values.Select(st => (st.File, st.LastNeedsSave || st.PendingSnapshot is not null)).ToList();
    }

    /// <summary>The watchdog loop: checks whether Mathcad's window responds, independently of the poll thread.</summary>
    private void Watch()
    {
        while (!_stopping)
        {
            try { CheckResponsive(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("Hang check failed", ex); }
            _stopped.WaitOne(_hang.IsUnresponsive ? WatchIntervalWhileHung : WatchInterval);
        }
    }

    private void CheckResponsive()
    {
        var pid = _mathcadPid;
        if (pid == 0) { _hang.Reset(); return; }
        bool responding;
        // Stamped before asking: a check that times out shows Mathcad was already unresponsive when it started.
        var checkedAt = DateTimeOffset.Now;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) { _hang.Reset(); return; }
            responding = p.Responding; // asks the window with a 5 s timeout, so a hung Mathcad makes this call slow
        }
        catch (ArgumentException) { _hang.Reset(); return; } // the process is gone
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
        if (_stopping) return;

        switch (_hang.Observe(responding, checkedAt))
        {
            case HangChange.Hung:
                Log.Warn($"ALERT Mathcad is not responding (for {HangThreshold.TotalSeconds:0}s)");
                MathcadNotResponding?.Invoke(_sheetsForWatchdog
                    .Select(s => new RecoverableSheet(s.File, _store.LatestGood(s.File), s.Unsaved))
                    .ToList());
                break;
            case HangChange.Recovered:
                Log.Info("Mathcad is responding again");
                SetStatus("Mathcad is responding again");
                break;
        }
        if (_hang.UnresponsiveFor(DateTimeOffset.Now) is { } t) SetStatus($"Mathcad is not responding (for {(int)t.TotalSeconds}s)");
    }

    /// <summary>
    /// An untitled sheet that vanished in the same poll a named one appeared, whose file was written just now, was
    /// most likely saved under that name: its snapshots join the named sheet's history. Snapshots of an untitled sheet
    /// carry the document ID its first save will have (checked live), so with several sheets of each they are paired
    /// by ID; a lone pair is joined unless their IDs differ.
    /// </summary>
    private void JoinFirstSaves(List<string> gone, List<string> newKeys)
    {
        var untitled = gone.Where(RestoreService.IsUntitled).ToList();
        var justSaved = DateTime.UtcNow - TimeSpan.FromSeconds(_settings.PollSeconds + 30);
        var named = newKeys.Where(k => !RestoreService.IsUntitled(k) && File.GetLastWriteTimeUtc(k) >= justSaved).ToList();
        if (untitled.Count == 0 || named.Count == 0) return;
        foreach (var u in untitled)
        {
            var from = _sheets[u].File;
            // Save-free snapshots of an untitled sheet are built on the blank template and carry its ID instead.
            var fromId = _store.ListVersions(from).FirstOrDefault(v => v.Kind != VersionKind.LiveExtract) is { } v
                ? DocumentIdOf(from, v) : null;
            var match = named.Where(n => fromId is not null && DocumentIdOnDisk(n) == fromId).ToList();
            if (match.Count == 0 && untitled.Count == 1 && named.Count == 1 &&
                (fromId is null || DocumentIdOnDisk(named[0]) is null)) match = named;
            if (match.Count != 1) continue;
            var to = _sheets[match[0]].File;
            var moved = _store.MoveVersions(from, to);
            named.Remove(match[0]);
            Log.Info($"{u} was saved as {match[0]}; {moved} version(s) moved into its history");
        }
    }

    private string? DocumentIdOf(TrackedFile file, VersionEntry v)
    {
        try { return HistoryStore.DocumentId(_store.ReadVersion(file, v), Path.GetExtension(v.FileName)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return null; }
    }

    private static string? DocumentIdOnDisk(string path)
    {
        try { return HistoryStore.DocumentId(WorksheetValidator.ReadShared(path), Path.GetExtension(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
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
        lock (_statusGate) // the poll thread and the watchdog both report status
        {
            if (s == Status) return;
            Status = s;
        }
        StatusChanged?.Invoke(s);
    }

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        _stopped.Set();
        _thread?.Join(TimeSpan.FromSeconds(10));
        _watchdog?.Join(TimeSpan.FromSeconds(7)); // may be inside a 5 s responsiveness check
        _wake.Dispose();
    }

    private sealed class SheetState(TrackedFile file)
    {
        public TrackedFile File { get; } = file;
        public DateTimeOffset FirstSeen { get; init; }
        public string LastSeenName { get; set; } = "";
        public (DateTime, long)? DiskStamp { get; set; }
        public DateTimeOffset? LastSnapshotAt { get; set; }
        public VersionEntry? PendingSnapshot { get; set; }
        public bool LastNeedsSave { get; set; }
        /// <summary>The last snapshot was a full copy with the same content as the version before it.</summary>
        public bool LastCopyWasSame { get; set; }
        /// <summary>Scan for equation errors each poll until this time (extended by edits and snapshots).</summary>
        public DateTimeOffset ScanUntil { get; set; }
        public List<string> CurrentErrors { get; set; } = [];
        public DateTimeOffset? LastErrorSnapshotAt { get; set; }
    }
}
