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
    private readonly ToolStripMenuItem _statusItem, _pauseItem, _startupItem;
    private readonly Icon _iconOk, _iconPaused, _iconAlert;
    private HistoryForm? _history;
    private Action? _balloonClick;

    public TrayApp()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _settings = AppSettings.Load();
        _store = new HistoryStore(_settings.ResolvedHistoryDir, _settings.MaxVersionsPerFile);
        _validator = new WorksheetValidator(Directory.Exists(_settings.SchemaDir) ? _settings.SchemaDir : null);
        if (_validator.SchemaError is { } se) Log.Warn(se);
        _restore = new RestoreService(_store, _validator);

        _iconOk = AppIcon.Create(AppIcon.Ok);
        _iconPaused = AppIcon.Create(AppIcon.Paused);
        _iconAlert = AppIcon.Create(AppIcon.Alert);

        _statusItem = new ToolStripMenuItem("Starting…") { Enabled = false };
        _pauseItem = new ToolStripMenuItem("Pause auto-snapshots", null, (_, _) => TogglePause()) { Checked = _settings.AutoSnapshotPaused };
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup()) { Checked = IsStartupEnabled() };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Version history…", null, (_, _) => ShowHistory()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new ToolStripMenuItem("Snapshot all open worksheets now", null, (_, _) => _service!.RequestSnapshotNow()));
        menu.Items.Add(_pauseItem);
        menu.Items.Add(BuildIntervalMenu());
        menu.Items.Add(new ToolStripSeparator());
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
        _service.RegionErrorsChanged += e => Post(() => OnRegionErrors(e));
        _service.Start();
    }

    private void Post(Action a) => _ui.Post(_ => a(), null);

    private ToolStripMenuItem BuildIntervalMenu()
    {
        var root = new ToolStripMenuItem("Auto-snapshot every");
        foreach (var (label, secs) in new[] { ("30 seconds", 30), ("1 minute", 60), ("2 minutes", 120), ("5 minutes", 300), ("10 minutes", 600) })
        {
            var item = new ToolStripMenuItem(label) { Checked = _settings.AutoSnapshotSeconds == secs, Tag = secs };
            item.Click += (_, _) =>
            {
                _settings.AutoSnapshotSeconds = secs;
                _settings.Save();
                foreach (ToolStripMenuItem i in root.DropDownItems) i.Checked = (int)i.Tag! == secs;
            };
            root.DropDownItems.Add(item);
        }
        return root;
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

    private void OnRegionErrors(RegionErrorsEvent e)
    {
        var list = string.Join("\n", e.Errors.Take(3)) + (e.Errors.Count > 3 ? $"\n…and {e.Errors.Count - 3} more" : "");
        Balloon($"{e.File.DisplayName}: {e.Errors.Count} region error(s)", list, ToolTipIcon.Warning, () => ShowHistory(e.File));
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
            _history = new HistoryForm(_store, _restore, _settings, () => _service.OpenPaths);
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
        _service.Dispose();
        _history?.Close();
        _tray.Visible = false;
        _tray.Dispose();
        Log.Info("MathcadVCS exiting");
        base.ExitThreadCore();
    }
}
