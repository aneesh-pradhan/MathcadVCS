using System.Diagnostics;
using MathcadVCS.App;
using MathcadVCS.App.Services;
using MathcadVCS.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace XmcdHistory;

/// <summary>Owns the snapshot service and the tray icon, and turns the service's events into notices and questions.</summary>
internal sealed class TrayController
{
    private const string AppName = "XmcdHistory";
    private static readonly (string Label, int Seconds)[] Intervals =
        [("30 seconds", 30), ("1 minute", 60), ("2 minutes", 120), ("5 minutes", 300), ("10 minutes", 600)];
    private static readonly (string Label, SnapshotMethod Method)[] Methods =
    [
        ("Automatic (save-free while a sheet has errors)", SnapshotMethod.Auto),
        ("Always save a full copy", SnapshotMethod.SaveCopy),
        ("Always save-free (equations only, never saves)", SnapshotMethod.SaveFree),
    ];

    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly AppSettings _atStart;
    private readonly HistoryStore _store;
    private readonly RestoreService _restore;
    private readonly SnapshotService _service;
    private readonly TrayIcon _tray;
    private readonly Notices _notices;
    private readonly Dictionary<string, DateTimeOffset> _lastErrorWarning = new(StringComparer.OrdinalIgnoreCase);
    private readonly EventWaitHandle _showRequest = new(false, EventResetMode.AutoReset, Program.ShowHistoryEventName);
    private readonly RegisteredWaitHandle _showWait;
    private readonly Timer _tempCleanup;
    private string _status = "Starting…";
    private HistoryWindow? _history;
    private SettingsWindow? _settingsWindow;

    /// <param name="migration">What came of moving an older build's data at this start, if there was any.</param>
    public TrayController(MigrationResult? migration)
    {
        _atStart = _settings.Clone();
        _store = new HistoryStore(_settings.ResolvedHistoryDir, _settings.MaxVersionsPerFile);
        var validator = new WorksheetValidator(Directory.Exists(_settings.SchemaDir) ? _settings.SchemaDir : null);
        if (validator.SchemaError is { } problem) Log.Warn(problem);
        _restore = new RestoreService(_store, validator);
        if (_store.RemoveEmptyUntitled() is > 0 and var empty) Log.Info($"Removed {empty} empty histories of sheets that were never saved");

        _service = new SnapshotService(_store, validator, _settings);
        _tray = new TrayIcon(AppName, Calm, Menu, () => ShowHistory());
        _notices = new Notices(_tray, a => Post(() => _ = OnNoticeClicked(a)));
        _service.StatusChanged += s => Post(() => OnStatus(s));
        _service.SnapshotStored += (_, _) => Post(() => _history?.OnVersionStored());
        _service.CorruptSaveDetected += e => Post(() => OnCorruptSave(e));
        _service.UnsavedWorkOnClose += e => Post(() => _ = OnUnsavedWork(e));
        _service.EquationErrorsFound += e => Post(() => OnEquationErrors(e));
        _service.MathcadCrashed += e => Post(() => _ = OnCrash(e));
        _service.MathcadNotResponding += e => Post(() => OnNotResponding(e));
        _service.Start();

        if (migration is { Succeeded: true })
            _notices.Show(new("Your history has a new folder", $"It was copied to {migration.To}. The old copy in {migration.From} is no longer used; " +
                "delete it when you like.", NoticeIcon.Info, new(NoticeActionKind.OpenFolder)) { Buttons = [("Open folder", new(NoticeActionKind.OpenFolder))] });
        else if (migration is not null)
            _notices.Show(new("Your history could not be moved", $"It is safe in {migration.From} and still used from there. {AppName} will try " +
                "again at its next start.", NoticeIcon.Warning, new(NoticeActionKind.OpenLog)) { Buttons = [("Open log", new(NoticeActionKind.OpenLog))] });

        _showWait = ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) => Post(() => ShowHistory()), null, Timeout.Infinite, executeOnlyOnce: false);

        // Compress versions stored by older builds; the store's lock keeps this safe alongside polling.
        Task.Run(() =>
        {
            try
            {
                var (n, saved) = _store.CompressExisting();
                if (n > 0) Log.Info($"Compressed {n} older versions, saving {saved / 1024.0 / 1024.0:0.0} MB");
            }
            catch (Exception ex) { Log.Error("Compressing older versions failed", ex); }
        });

        // Old copies opened from history. First run after a minute, once the poll loop knows which sheets are open.
        _tempCleanup = new Timer(_ => CleanTempCopies(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6));
    }

    private TrayState Calm => _settings.AutoSnapshotPaused ? TrayState.Paused : TrayState.Ok;

    private void Post(DispatcherQueueHandler action) => _ui.TryEnqueue(action);

    private void CleanTempCopies()
    {
        try
        {
            var n = TempCopies.Clean(_restore.TempDir, _store, _service.OpenPaths, DateTime.UtcNow, TempCopies.MaxAge);
            if (n > 0) Log.Info($"Deleted {n} copies older than {TempCopies.MaxAge.TotalDays:0} days from {_restore.TempDir}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("Cleaning up old copies failed", ex); }
    }

    private IReadOnlyList<TrayMenuItem> Menu() =>
    [
        new(_status),
        TrayMenuItem.Separator,
        new("Version history", () => ShowHistory()) { Default = true },
        new("Snapshot all open worksheets now", _service.RequestSnapshotNow),
        new("Pause auto-snapshots", TogglePause) { Checked = _settings.AutoSnapshotPaused },
        new("Auto-snapshot every")
        {
            Children = Intervals.Select(i => new TrayMenuItem(i.Label, () => Change(() => _settings.AutoSnapshotSeconds = i.Seconds))
                { Checked = i.Seconds == _settings.AutoSnapshotSeconds }).Append(CustomInterval()).ToList(),
        },
        new("Snapshot method")
        {
            Children = Methods.Select(m => new TrayMenuItem(m.Label, () => Change(() => _settings.SnapshotMethod = m.Method))
                { Checked = m.Method == _settings.SnapshotMethod }).ToList(),
        },
        new("Warn about equation errors", () => Change(() => _settings.WarnOnEquationErrors = !_settings.WarnOnEquationErrors))
            { Checked = _settings.WarnOnEquationErrors },
        TrayMenuItem.Separator,
        new("Settings", ShowSettings),
        new("Open history folder", () => Shell.OpenFolder(_store.Root)),
        new("Open log", () => Shell.Open(Log.PathName)),
        new("Start with Windows", ToggleStartup) { Checked = Startup.IsRegistered && !Startup.IsOffInWindows },
        TrayMenuItem.Separator,
        new("Exit", Exit),
    ];

    private void Change(Action change)
    {
        change();
        _settings.Save();
        OnSettingsChanged();
    }

    /// <summary>Brings everything in line with the settings, whether the menu or the settings window changed them.</summary>
    private void OnSettingsChanged()
    {
        _store.MaxVersionsPerFile = _settings.MaxVersionsPerFile;
        if (_tray.State != TrayState.Alert) _tray.State = Calm;
        _service.PollNow(); // picks up a new poll interval, pause state or autosave folder straight away
        _history?.OnSettingsChanged();
        _settingsWindow?.Fill();
    }

    private TrayMenuItem CustomInterval()
    {
        var custom = Intervals.All(i => i.Seconds != _settings.AutoSnapshotSeconds);
        return new(custom ? $"Custom ({VersionText.Duration(_settings.AutoSnapshotSeconds)})…" : "Custom…", ShowSettings) { Checked = custom };
    }

    private void TogglePause()
    {
        Change(() => _settings.AutoSnapshotPaused = !_settings.AutoSnapshotPaused);
        _tray.State = Calm;
    }

    private void ToggleStartup()
    {
        try { Shell.StartWithWindows(!Startup.IsRegistered || Startup.IsOffInWindows); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Changing the startup entry failed", ex);
            _ = Tell($"Starting with Windows could not be changed: {ex.Message}");
        }
        _settingsWindow?.Fill();
    }

    private void OnStatus(string status)
    {
        _status = status;
        _tray.Tip = $"{AppName} · {status}";
        if (_tray.State != TrayState.Alert) _tray.State = Calm;
        _history?.ShowServiceStatus(status);
    }

    private void OnCorruptSave(CorruptSaveEvent e)
    {
        Log.Warn($"ALERT corrupt save: {e.File.SourcePath} ({e.Bad.Status}); last good = {e.LastGood?.Id ?? "none"}");
        _tray.State = TrayState.Alert;
        var good = e.LastGood is null ? "No earlier good version is stored yet." : $"Last good version: {VersionText.Name(e.LastGood)}.";
        _notices.Show(new($"{e.File.DisplayName} may be corrupted", $"{e.Bad.Messages.FirstOrDefault() ?? VersionText.Status(e.Bad.Status)}\n{good}",
            NoticeIcon.Error, NoticeAction.HistoryOf(e.File))
        {
            Tag = "corrupt",
            Buttons = e.LastGood is null ? [HistoryButton(e.File)] : [("Open last good copy", NoticeAction.OpenCopy(e.File, e.LastGood)), HistoryButton(e.File)],
        });
    }

    private void OnEquationErrors(EquationErrorsEvent e)
    {
        if (!_settings.WarnOnEquationErrors) return;
        // One warning per sheet per minute; the errors are also listed on each snapshot in the history window.
        var now = DateTimeOffset.Now;
        if (_lastErrorWarning.TryGetValue(e.File.Key, out var last) && now - last < TimeSpan.FromMinutes(1)) return;
        _lastErrorWarning[e.File.Key] = now;

        static string Message(string s) => s.IndexOf("): ", StringComparison.Ordinal) is var i and >= 0 ? s[(i + 3)..] : s;
        var shown = string.Join("\n", e.NewErrors.Take(2).Select(Message)) + (e.NewErrors.Count > 2 ? $"\n…and {e.NewErrors.Count - 2} more" : "");
        var backup = e.Backup is { } b ? $"Your work is backed up (snapshot {b.Time.LocalDateTime:T})."
            : _settings.AutoSnapshotPaused ? "Snapshots are paused, so this is not backed up." : "The backup snapshot failed; see the log.";
        _notices.Show(new($"{e.File.DisplayName}: equation error", $"{shown}\nSaving a sheet Mathcad can't evaluate may crash it. {backup}",
            NoticeIcon.Warning, NoticeAction.HistoryOf(e.File)) { Tag = "equations", KeepFor = TimeSpan.FromHours(12), Buttons = [HistoryButton(e.File)] });
    }

    private void OnNotResponding(IReadOnlyList<RecoverableSheet> sheets)
    {
        _tray.State = TrayState.Alert;
        var withWork = WithUnsavedWork(sheets);
        var detail = withWork.Count == 0 ? "No open sheet has unsaved changes."
            : string.Join("\n", withWork.Take(3).Select(s => $"{s.File.DisplayName}: {VersionText.Recovery(s.Version, DateTimeOffset.Now)}"));
        var file = withWork.FirstOrDefault().File;
        _notices.Show(new("Mathcad is not responding", $"If it crashes, {AppName} will offer these versions:\n{detail}", NoticeIcon.Warning,
            NoticeAction.HistoryOf(file)) { Tag = "hang", KeepFor = TimeSpan.FromHours(1), Buttons = [HistoryButton(file)] });
    }

    private static (string, NoticeAction) HistoryButton(TrackedFile? file) => ("Version history", NoticeAction.HistoryOf(file));

    private async Task OnNoticeClicked(NoticeAction action)
    {
        Log.Info($"Notification clicked: {action.Kind} {action.File} {action.Version}");
        // The notification may be days old: the worksheet or the version can be gone by now.
        var file = _store.ListTracked().FirstOrDefault(f => f.Key == action.File);
        try
        {
            switch (action.Kind)
            {
                case NoticeActionKind.OpenFolder: Shell.OpenFolder(AppSettings.DataDir); break;
                case NoticeActionKind.OpenLog: Shell.Open(Log.PathName); break;
                case NoticeActionKind.OpenCopy when file is not null && _store.ListVersions(file).FirstOrDefault(v => v.Id == action.Version) is { } version:
                    await MathcadLauncher.OpenAsync(_restore.MakeTempCopy(file, version), _settings);
                    break;
                default: ShowHistory(file); break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Notification action failed", ex);
            await Tell($"That did not work: {ex.Message}");
        }
    }

    private static List<(TrackedFile File, VersionEntry Version)> WithUnsavedWork(IEnumerable<RecoverableSheet> sheets) =>
        sheets.Where(s => s.HadUnsavedChanges && s.Latest is not null).Select(s => (s.File, s.Latest!)).ToList();

    private async Task OnCrash(CrashEvent e)
    {
        _tray.State = TrayState.Alert;
        var code = e.ExitCode is { } c ? $"0x{c:X8}" : "unknown";
        var withWork = WithUnsavedWork(e.Sheets);
        Log.Warn($"Crash dialog: exit {code}; {withWork.Count} sheet(s) had unsaved changes");
        if (withWork.Count == 0)
        {
            _notices.Show(new("Mathcad closed unexpectedly", e.Sheets.Count == 0 ? "No worksheets were open." :
                "None of the open worksheets had unsaved changes. Their history is intact.", NoticeIcon.Warning, NoticeAction.History)
                { Tag = "crash", Buttons = [HistoryButton(null)] });
            return;
        }
        var lines = string.Join("\n", withWork.Select(s => $"  • {s.File.DisplayName}: {VersionText.Recovery(s.Version, DateTimeOffset.Now)}"));
        var yes = await Native.AskAsync($"Mathcad closed unexpectedly (exit code {code}). These worksheets had unsaved changes:\n\n{lines}\n\n" +
            "Open these recovered versions in Mathcad now? They open as copies; your files are not changed. " +
            "Use File > Save As in Mathcad to keep one, or restore it from the version history.", $"{AppName}: Mathcad crashed");
        Log.Info($"Crash prompt answered: {(yes ? "Yes" : "No")}");
        if (!yes) { ShowHistory(withWork[0].File); return; }
        foreach (var (file, version) in withWork)
        {
            try
            {
                var copy = _restore.MakeTempCopy(file, version);
                await MathcadLauncher.OpenAsync(copy, _settings);
                Log.Info($"Opened recovered copy {copy}");
            }
            catch (Exception ex)
            {
                Log.Error($"Could not open recovered copy of {file.DisplayName}", ex);
                await Tell($"Could not open the recovered copy of {file.DisplayName}: {ex.Message}");
            }
        }
    }

    private async Task OnUnsavedWork(UnsavedWorkEvent e)
    {
        Log.Warn($"ALERT unsaved work on close: {e.File.SourcePath}; snapshot {e.Snapshot.Id}");
        _tray.State = TrayState.Alert;
        var untitled = RestoreService.IsUntitled(e.File.SourcePath);
        var yes = await Native.AskAsync(untitled
            ? $"\"{e.File.DisplayName}\" was closed without ever being saved.\n\n{AppName} has a snapshot from {e.Snapshot.Time:T}. Save it somewhere?"
            : $"\"{e.File.DisplayName}\" was closed, but its last changes were never saved to\n{e.File.SourcePath}\n\n" +
              $"(An {AppName} snapshot at {e.Snapshot.Time:T} cleared Mathcad's unsaved-changes prompt.)\n\n" +
              "Write that snapshot to the original file now? The current file is kept in history first.", $"{AppName}: unsaved work recovered");
        Log.Info($"Unsaved-work prompt answered: {(yes ? "Yes" : "No")}");
        if (!yes || untitled)
        {
            var window = ShowHistory(e.File);
            if (yes) await window.SaveCopyAsync(e.File, e.Snapshot);
            return;
        }
        try
        {
            _restore.RestoreToOriginal(e.File, e.Snapshot);
            Log.Info($"Restored {e.Snapshot.Id} to {e.File.SourcePath}");
            _notices.Show(new("Restored", $"{e.File.DisplayName} now contains the snapshot from {e.Snapshot.Time:T}.", NoticeIcon.Info,
                NoticeAction.HistoryOf(e.File)) { Tag = "restored", Buttons = [HistoryButton(e.File)] });
            _tray.State = Calm;
        }
        catch (Exception ex)
        {
            Log.Error("Restore after close failed", ex);
            await Tell($"Could not restore: {ex.Message}");
        }
    }

    private static Task Tell(string problem) => Task.Run(() => Native.Message(problem, AppName, Native.MB_ICONERROR));

    private HistoryWindow ShowHistory(TrackedFile? select = null)
    {
        if (_history is null)
        {
            _history = new HistoryWindow(_store, _restore, _settings, () => _service.OpenPaths, ShowSettings);
            _history.Closed += (_, _) => _history = null;
            _history.ShowServiceStatus(_status);
        }
        _history.Show(select);
        _tray.State = Calm;
        return _history;
    }

    private void ShowSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, _atStart, _store, OnSettingsChanged, () => _history?.OnVersionStored(), Restart);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        WindowFrame.BringToFront(_settingsWindow);
    }

    private void Restart()
    {
        Log.Info("Restarting to apply settings");
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Program.RestartArgument) { UseShellExecute = false }); }
        catch (Exception ex)
        {
            Log.Error("Restart failed", ex);
            _ = Tell($"Could not restart: {ex.Message}\nExit and start {AppName} again to apply the change.");
            return;
        }
        Exit();
    }

    private void Exit()
    {
        _showWait.Unregister(null);
        _showRequest.Dispose();
        _tempCleanup.Dispose();
        _service.Dispose();
        _history?.Close();
        _settingsWindow?.Close();
        _notices.Dispose();
        _tray.Dispose();
        Log.Info("XmcdHistory exiting");
        Application.Current.Exit();
    }
}

/// <summary>Opens files, folders and settings with whatever Windows uses for them.</summary>
internal static class Shell
{
    public static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    public static void OpenFolder(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });

    /// <summary>Turns starting at sign-in on or off. If the user turned it off in Windows, opens the page where they can turn it back on.</summary>
    public static void StartWithWindows(bool on)
    {
        Startup.Register(on);
        Log.Info($"Start with Windows: {(on ? "on" : "off")}");
        if (on && Startup.IsOffInWindows) Open("ms-settings:startupapps");
    }

    public static void Reveal(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
}
