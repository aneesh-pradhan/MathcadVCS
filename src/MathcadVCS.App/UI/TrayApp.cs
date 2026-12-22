using System.Diagnostics;
using MathcadVCS.App.Services;
using MathcadVCS.Core;
using Microsoft.Win32;

namespace MathcadVCS.App.UI;

internal sealed class TrayApp : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "MathcadVCS";

    private readonly AppSettings _settings;
    private readonly HistoryStore _store;
    private readonly WorksheetValidator _validator;
    private readonly RestoreService _restore;
    private readonly SnapshotService _service;
    private readonly NotifyIcon _tray;
    private readonly SynchronizationContext _ui;
    private readonly ToolStripMenuItem _statusItem, _pauseItem, _startupItem, _warnItem;
    private readonly Dictionary<string, DateTimeOffset> _lastErrorWarning = new(StringComparer.OrdinalIgnoreCase);
    private readonly Icon _iconOk, _iconPaused, _iconAlert;
    private readonly ToolStripMenuItem _intervalMenu, _methodMenu;
    private HistoryForm? _history;
    private SettingsForm? _settingsForm;
    private readonly EventWaitHandle _showHistoryRequest = new(false, EventResetMode.AutoReset, Program.ShowHistoryEventName);
    private readonly RegisteredWaitHandle _showHistoryWait;
    private readonly System.Threading.Timer _tempCleanup;
    private Action? _balloonClick;

    /// <param name="migration">What came of moving an older build's data at this start, if there was any.</param>
    public TrayApp(MigrationResult? migration = null)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _settings = AppSettings.Load();
        _store = new HistoryStore(_settings.ResolvedHistoryDir, _settings.MaxVersionsPerFile);
        _validator = new WorksheetValidator(Directory.Exists(_settings.SchemaDir) ? _settings.SchemaDir : null);
        if (_validator.SchemaError is { } se) Log.Warn(se);
        _restore = new RestoreService(_store, _validator);
        if (_store.RemoveEmptyUntitled() is > 0 and var empty) Log.Info($"Removed {empty} empty histories of sheets that were never saved");

        _iconOk = AppIcon.Create(AppIcon.Ok);
        _iconPaused = AppIcon.Create(AppIcon.Paused);
        _iconAlert = AppIcon.Create(AppIcon.Alert);

        _statusItem = new ToolStripMenuItem("Starting…") { Enabled = false };
        _pauseItem = new ToolStripMenuItem("Pause auto-snapshots", null, (_, _) => TogglePause()) { Checked = _settings.AutoSnapshotPaused };
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup()) { Checked = IsStartupEnabled() };
        _warnItem = new ToolStripMenuItem("Warn about equation errors", null, (_, _) => ToggleWarnings()) { Checked = _settings.WarnOnEquationErrors };

        _intervalMenu = BuildIntervalMenu();
        _methodMenu = BuildMethodMenu();

        var menu = new ContextMenuStrip();
        menu.Opening += (_, _) => SyncMenu();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Version history…", null, (_, _) => ShowHistory()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new ToolStripMenuItem("Snapshot all open worksheets now", null, (_, _) => _service!.RequestSnapshotNow()));
        menu.Items.Add(_pauseItem);
        menu.Items.Add(_intervalMenu);
        menu.Items.Add(_methodMenu);
        menu.Items.Add(_warnItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => ShowSettings()));
        menu.Items.Add(new ToolStripMenuItem("Open history folder", null, (_, _) => OpenFolder(_store.Root)));
        menu.Items.Add(new ToolStripMenuItem("Open log", null, (_, _) => OpenFile(Log.PathName)));
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()));

        _tray = new NotifyIcon
        {
            Icon = _settings.AutoSnapshotPaused ? _iconPaused : _iconOk,
            Text = "MathcadVCS",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowHistory();
        _tray.BalloonTipClicked += (_, _) => { var a = _balloonClick; _balloonClick = null; a?.Invoke(); };

        _service = new SnapshotService(_store, _validator, _settings);
        _service.StatusChanged += s => Post(() => OnStatus(s));
        _service.SnapshotStored += (f, e) => Post(() => _history?.OnVersionStored(f, e));
        _service.CorruptSaveDetected += e => Post(() => OnCorruptSave(e));
        _service.UnsavedWorkOnClose += e => Post(() => OnUnsavedWork(e));
        _service.EquationErrorsFound += e => Post(() => OnEquationErrors(e));
        _service.MathcadCrashed += e => Post(() => OnCrash(e));
        _service.MathcadNotResponding += e => Post(() => OnNotResponding(e));
        _service.Start();

        if (migration is { Succeeded: true })
            Balloon("Your history has a new folder", $"It was copied to {migration.To}. The old copy in {migration.From} is no longer used; " +
                "delete it when you like.", ToolTipIcon.Info, () => OpenFolder(migration.To));
        else if (migration is not null)
            Balloon("Your history could not be moved", $"It is safe in {migration.From} and still used from there. MathcadVCS will try " +
                "again at its next start.", ToolTipIcon.Warning, () => OpenFile(Log.PathName));

        _showHistoryWait = ThreadPool.RegisterWaitForSingleObject(_showHistoryRequest,
            (_, _) => Post(() => ShowHistory()), null, Timeout.Infinite, executeOnlyOnce: false);

        // Compress versions stored by older builds, in the background; the store's lock keeps this safe alongside polling.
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
        _tempCleanup = new System.Threading.Timer(_ => CleanTempCopies(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6));
    }

    private void CleanTempCopies()
    {
        try
        {
            var n = TempCopies.Clean(_restore.TempDir, _store, _service.OpenPaths, DateTime.UtcNow, TempCopies.MaxAge);
            if (n > 0) Log.Info($"Deleted {n} copies older than {TempCopies.MaxAge.TotalDays:0} days from {_restore.TempDir}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("Cleaning up old copies failed", ex); }
    }

    private void Post(Action a) => _ui.Post(_ => a(), null);

    private static readonly (string Label, int Seconds)[] IntervalPresets =
        [("30 seconds", 30), ("1 minute", 60), ("2 minutes", 120), ("5 minutes", 300), ("10 minutes", 600)];

    private ToolStripMenuItem BuildIntervalMenu()
    {
        var root = new ToolStripMenuItem("Auto-snapshot every");
        foreach (var (label, secs) in IntervalPresets)
        {
            var item = new ToolStripMenuItem(label) { Tag = secs };
            item.Click += (_, _) =>
            {
                _settings.AutoSnapshotSeconds = secs;
                _settings.Save();
            };
            root.DropDownItems.Add(item);
        }
        root.DropDownItems.Add(new ToolStripMenuItem("Custom…", null, (_, _) => ShowSettings()));
        return root;
    }

    private ToolStripMenuItem BuildMethodMenu()
    {
        var root = new ToolStripMenuItem("Snapshot method");
        foreach (var (label, method) in new[]
                 {
                     ("Automatic (save-free while a sheet has errors)", SnapshotMethod.Auto),
                     ("Always save a full copy", SnapshotMethod.SaveCopy),
                     ("Always save-free (equations only, never saves)", SnapshotMethod.SaveFree),
                 })
        {
            var item = new ToolStripMenuItem(label) { Tag = method };
            item.Click += (_, _) =>
            {
                _settings.SnapshotMethod = method;
                _settings.Save();
            };
            root.DropDownItems.Add(item);
        }
        return root;
    }

    /// <summary>Brings the menu's checkmarks in line with the settings, which the settings window can also change.</summary>
    private void SyncMenu()
    {
        _pauseItem.Checked = _settings.AutoSnapshotPaused;
        _warnItem.Checked = _settings.WarnOnEquationErrors;
        _startupItem.Checked = IsStartupEnabled();
        var preset = IntervalPresets.Any(p => p.Seconds == _settings.AutoSnapshotSeconds);
        foreach (ToolStripMenuItem i in _intervalMenu.DropDownItems)
        {
            if (i.Tag is int secs) i.Checked = secs == _settings.AutoSnapshotSeconds;
            else
            {
                i.Checked = !preset;
                i.Text = preset ? "Custom…" : $"Custom ({FormatSeconds(_settings.AutoSnapshotSeconds)})…";
            }
        }
        foreach (ToolStripMenuItem i in _methodMenu.DropDownItems) i.Checked = (SnapshotMethod)i.Tag! == _settings.SnapshotMethod;
    }

    private static string FormatSeconds(int secs) =>
        secs < 60 ? $"{secs} s" : secs % 60 == 0 ? $"{secs / 60} min" : $"{secs / 60} min {secs % 60} s";

    private void ShowSettings(IWin32Window? owner = null)
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Activate();
            return;
        }
        using var form = _settingsForm = new SettingsForm(_settings, _store, IsStartupEnabled());
        try
        {
            if (form.ShowDialog(owner) != DialogResult.OK || form.Result is not { } updated) return;
            ApplySettings(updated, form.StartWithWindows, form.PruneNow);
        }
        finally { _settingsForm = null; }
    }

    private void ApplySettings(AppSettings updated, bool startWithWindows, bool pruneNow)
    {
        var before = _settings.Clone();
        _settings.CopyFrom(updated);
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Saving settings failed", ex);
            MessageBox.Show($"The settings are in effect but could not be saved: {ex.Message}", "MathcadVCS",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        Log.Info($"Settings changed: poll {_settings.PollSeconds}s, auto-snapshot {_settings.AutoSnapshotSeconds}s, " +
                 $"method {_settings.SnapshotMethod}, max {_settings.MaxVersionsPerFile}, paused {_settings.AutoSnapshotPaused}, " +
                 $"warn {_settings.WarnOnEquationErrors}, history '{_settings.HistoryDir}', mathcad '{_settings.MathcadDir}', " +
                 $"autosave '{_settings.MathcadAutosaveDir}'");

        _store.MaxVersionsPerFile = _settings.MaxVersionsPerFile;
        if (pruneNow)
        {
            Task.Run(() =>
            {
                try
                {
                    Log.Info($"Removed {_store.PruneAll()} versions over the new limit of {_settings.MaxVersionsPerFile}");
                    Post(() => _history?.Reload()); // drop the removed versions from an open history window
                }
                catch (Exception ex) { Log.Error("Applying the new version limit failed", ex); }
            });
        }
        if (startWithWindows != IsStartupEnabled()) ToggleStartup();
        if (_tray.Icon != _iconAlert) _tray.Icon = _settings.AutoSnapshotPaused ? _iconPaused : _iconOk;
        _service.PollNow(); // picks up a new poll interval, pause state or autosave folder straight away

        if (AppSettings.ChangesNeedingRestart(before, _settings) is { Count: > 0 } changes)
        {
            var answer = MessageBox.Show($"The new {string.Join(" and ", changes)} takes effect when MathcadVCS restarts.\n\nRestart now?",
                "MathcadVCS", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes) Restart();
        }
    }

    private void Restart()
    {
        Log.Info("Restarting to apply settings");
        try
        {
            System.Diagnostics.Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Program.RestartArgument) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Error("Restart failed", ex);
            MessageBox.Show($"Could not restart: {ex.Message}\nExit and start MathcadVCS again to apply the change.", "MathcadVCS",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        ExitThread();
    }

    private void OnStatus(string s)
    {
        _statusItem.Text = s;
        var tip = $"MathcadVCS · {s}";
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;
        if (_tray.Icon != _iconAlert) _tray.Icon = _settings.AutoSnapshotPaused ? _iconPaused : _iconOk;
    }

    private void OnCorruptSave(CorruptSaveEvent e)
    {
        Log.Warn($"ALERT corrupt save: {e.File.SourcePath} ({e.Bad.Status}); last good = {e.LastGood?.Id ?? "none"}");
        _tray.Icon = _iconAlert;
        var good = e.LastGood is null ? "No earlier good version is stored yet." : $"Last good version: {e.LastGood.Time:t} ({e.LastGood.Kind}).";
        Balloon($"{e.File.DisplayName} may be corrupted",
            $"{e.Bad.Status}: {e.Bad.Messages.FirstOrDefault() ?? ""}\n{good}\nClick to open history.", ToolTipIcon.Error,
            () => ShowHistory(e.File));
    }

    private void OnUnsavedWork(UnsavedWorkEvent e)
    {
        Log.Warn($"ALERT unsaved work on close: {e.File.SourcePath}; snapshot {e.Snapshot.Id}");
        _tray.Icon = _iconAlert;
        var untitled = RestoreService.IsUntitled(e.File.SourcePath);
        var text = untitled
            ? $"\"{e.File.DisplayName}\" was closed without ever being saved.\n\nMathcadVCS has a snapshot from {e.Snapshot.Time:T}. Save it somewhere?"
            : $"\"{e.File.DisplayName}\" was closed, but its last changes were never saved to\n{e.File.SourcePath}\n\n" +
              $"(A MathcadVCS snapshot at {e.Snapshot.Time:T} cleared Mathcad's unsaved-changes prompt.)\n\n" +
              "Write that snapshot to the original file now? The current file is kept in history first.";
        var answer = MessageBox.Show(text, "MathcadVCS: unsaved work recovered", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
        Log.Info($"Unsaved-work prompt answered: {answer}");
        if (answer != DialogResult.Yes) { ShowHistory(e.File); return; }
        try
        {
            if (untitled)
            {
                using var dlg = new SaveFileDialog { Filter = "Mathcad worksheet (*.xmcd)|*.xmcd", FileName = "Recovered.xmcd" };
                if (dlg.ShowDialog() == DialogResult.OK) _restore.SaveCopy(e.File, e.Snapshot, dlg.FileName);
            }
            else
            {
                _restore.RestoreToOriginal(e.File, e.Snapshot);
                Log.Info($"Restored {e.Snapshot.Id} to {e.File.SourcePath}");
                Balloon("Restored", $"{e.File.DisplayName} now contains the snapshot from {e.Snapshot.Time:T}.", ToolTipIcon.Info);
            }
            _tray.Icon = _iconOk;
        }
        catch (Exception ex)
        {
            Log.Error("Restore after close failed", ex);
            MessageBox.Show($"Could not restore: {ex.Message}", "MathcadVCS", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnEquationErrors(EquationErrorsEvent e)
    {
        if (!_settings.WarnOnEquationErrors) return;
        // One warning per sheet per minute; the errors are also listed on each snapshot in the history window.
        var now = DateTimeOffset.Now;
        if (_lastErrorWarning.TryGetValue(e.File.Key, out var last) && now - last < TimeSpan.FromMinutes(1)) return;
        _lastErrorWarning[e.File.Key] = now;

        static string Msg(string s) => s.IndexOf("): ", StringComparison.Ordinal) is var i and >= 0 ? s[(i + 3)..] : s;
        var shown = string.Join("\n", e.NewErrors.Take(2).Select(Msg)) + (e.NewErrors.Count > 2 ? $"\n…and {e.NewErrors.Count - 2} more" : "");
        var backup = e.Backup is { } b
            ? $"Your work is backed up (snapshot {b.Time.LocalDateTime:T})."
            : _settings.AutoSnapshotPaused ? "Snapshots are paused, so this is not backed up." : "The backup snapshot failed; see the log.";
        Balloon($"{e.File.DisplayName}: equation error", $"{shown}\nSaving a sheet Mathcad can't evaluate may crash it. {backup}",
            ToolTipIcon.Warning, () => ShowHistory(e.File));
    }

    private void OnCrash(CrashEvent e)
    {
        _tray.Icon = _iconAlert;
        var code = e.ExitCode is { } c ? $"0x{c:X8}" : "unknown";
        var withWork = e.Sheets.Where(s => s.HadUnsavedChanges && s.Latest is not null).ToList();
        Log.Warn($"Crash dialog: exit {code}; {withWork.Count} sheet(s) had unsaved changes");
        if (withWork.Count == 0)
        {
            Balloon("Mathcad closed unexpectedly", e.Sheets.Count == 0 ? "No worksheets were open." :
                "None of the open worksheets had unsaved changes. Their history is intact.", ToolTipIcon.Warning, () => ShowHistory());
            return;
        }
        var lines = string.Join("\n", withWork.Select(s => $"  • {s.File.DisplayName}: {DescribeVersion(s.Latest!)}"));
        var text = $"Mathcad closed unexpectedly (exit code {code}). These worksheets had unsaved changes:\n\n{lines}\n\n" +
                   "Open these recovered versions in Mathcad now? They open as copies; your files are not changed. " +
                   "Use File > Save As in Mathcad to keep one, or restore it from Version history.";
        var answer = MessageBox.Show(text, "MathcadVCS: Mathcad crashed", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
        Log.Info($"Crash prompt answered: {answer}");
        if (answer != DialogResult.Yes) { ShowHistory(withWork[0].File); return; }
        foreach (var s in withWork)
        {
            try
            {
                var copy = _restore.MakeTempCopy(s.File, s.Latest!);
                Process.Start(new ProcessStartInfo(copy) { UseShellExecute = true });
                Log.Info($"Opened recovered copy {copy}");
            }
            catch (Exception ex)
            {
                Log.Error($"Could not open recovered copy of {s.File.DisplayName}", ex);
                MessageBox.Show($"Could not open the recovered copy of {s.File.DisplayName}: {ex.Message}", "MathcadVCS",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void OnNotResponding(IReadOnlyList<RecoverableSheet> sheets)
    {
        _tray.Icon = _iconAlert;
        var withWork = sheets.Where(s => s.HadUnsavedChanges && s.Latest is not null).ToList();
        var detail = withWork.Count == 0
            ? "No open sheet has unsaved changes."
            : string.Join("\n", withWork.Take(3).Select(s => $"{s.File.DisplayName}: {DescribeVersion(s.Latest!)}"));
        Balloon("Mathcad is not responding", $"If it crashes, MathcadVCS will offer these versions:\n{detail}", ToolTipIcon.Warning,
            () => ShowHistory(withWork.FirstOrDefault()?.File));
    }

    private static string DescribeVersion(VersionEntry v)
    {
        var kind = v.Kind switch
        {
            VersionKind.LiveExtract => "save-free snapshot",
            VersionKind.UserSave => "your last save",
            VersionKind.Baseline => "the file as opened",
            VersionKind.MathcadAutosave => "Mathcad autosave",
            _ => "snapshot",
        };
        var age = DateTimeOffset.Now - v.Time;
        var ago = age.TotalMinutes < 1 ? "under a minute ago" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : $"at {v.Time.LocalDateTime:g}";
        return $"{kind}, {ago}";
    }

    private void ToggleWarnings()
    {
        _settings.WarnOnEquationErrors = !_settings.WarnOnEquationErrors;
        _settings.Save();
        _warnItem.Checked = _settings.WarnOnEquationErrors;
    }

    private void Balloon(string title, string text, ToolTipIcon icon, Action? onClick = null)
    {
        _balloonClick = onClick;
        _tray.ShowBalloonTip(8000, title, text.Length > 250 ? text[..250] + "…" : text, icon);
    }

    private void ShowHistory(TrackedFile? select = null)
    {
        if (_history is null || _history.IsDisposed)
        {
            _history = new HistoryForm(_store, _restore, _settings, () => _service.OpenPaths, ShowSettings);
            _history.FormClosed += (_, _) => _history = null;
        }
        _history.Show();
        if (_history.WindowState == FormWindowState.Minimized) _history.WindowState = FormWindowState.Normal;
        _history.Activate();
        _history.Reload(select);
        if (_tray.Icon == _iconAlert) _tray.Icon = _settings.AutoSnapshotPaused ? _iconPaused : _iconOk;
    }

    private void TogglePause()
    {
        _settings.AutoSnapshotPaused = !_settings.AutoSnapshotPaused;
        _settings.Save();
        _pauseItem.Checked = _settings.AutoSnapshotPaused;
        _tray.Icon = _settings.AutoSnapshotPaused ? _iconPaused : _iconOk;
        _service.PollNow();
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    private void ToggleStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (IsStartupEnabled()) key.DeleteValue(RunValue, false);
        else key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
        _startupItem.Checked = IsStartupEnabled();
    }

    private static void OpenFolder(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    private static void OpenFile(string path) { if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }

    protected override void ExitThreadCore()
    {
        _showHistoryWait.Unregister(null);
        _showHistoryRequest.Dispose();
        _tempCleanup.Dispose();
        _service.Dispose();
        _history?.Close();
        _settingsForm?.Close();
        _tray.Visible = false;
        _tray.Dispose();
        Log.Info("MathcadVCS exiting");
        base.ExitThreadCore();
    }
}
