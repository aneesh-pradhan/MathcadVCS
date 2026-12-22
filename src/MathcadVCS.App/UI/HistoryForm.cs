using System.Diagnostics;
using System.Xml;
using MathcadVCS.Core;

namespace MathcadVCS.App.UI;

/// <summary>Lists tracked worksheets and their versions; restore, open, compare.</summary>
internal sealed class HistoryForm : Form
{
    private readonly HistoryStore _store;
    private readonly RestoreService _restore;
    private readonly AppSettings _settings;
    private readonly Func<IReadOnlyList<string>> _openPaths;

    private readonly ListBox _files = new() { Dock = DockStyle.Fill, IntegralHeight = false, DisplayMember = nameof(FileItem.Label) };
    private readonly ListView _versions = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true,
        ShowItemToolTips = true,
    };
    private readonly Label _path = new() { Dock = DockStyle.Top, AutoEllipsis = true, Height = 22, Padding = new Padding(4, 4, 4, 0) };
    private readonly TextBox _details = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font(FontFamily.GenericMonospace, 9f) };
    private readonly Button _open = new() { Text = "Open copy in Mathcad", AutoSize = true };
    private readonly Button _view = new() { Text = "View in browser", AutoSize = true };
    private readonly Button _saveAs = new() { Text = "Save copy as…", AutoSize = true };
    private readonly Button _restoreBtn = new() { Text = "Restore to original…", AutoSize = true };
    private readonly Button _compare = new() { Text = "Open in Worksheet Compare", AutoSize = true };
    private readonly Dictionary<(string, string), DiffView> _diffCache = new();
    private readonly GraphicChangesPanel _graphics = new();
    private SplitContainer? _rightSplit;
    private readonly SplitContainer _detailSplit = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Panel2Collapsed = true };

    /// <summary>A diff as shown: the change list, and the plots and pictures to show before/after.</summary>
    private sealed record DiffView(string[] Lines, IReadOnlyList<DiffItem> Graphics);
    private readonly Button _reveal = new() { Text = "Show file", AutoSize = true };
    private readonly Button _labelBtn = new() { Text = "Label…", AutoSize = true };
    private readonly Button _pinBtn = new() { Text = "Pin", AutoSize = true };
    private readonly Button _gitBtn = new() { Text = "Export to Git…", AutoSize = true };
    private readonly Button _settingsBtn = new() { Text = "Settings…", AutoSize = true };
    private readonly CheckBox _onlyMarked = new() { Text = "Only labeled or pinned", AutoSize = true, Padding = new Padding(8, 5, 0, 0) };
    private readonly ToolStripMenuItem _menuLabel = new("Label…") { ShortcutKeyDisplayString = "F2" };
    private readonly ToolStripMenuItem _menuPin = new("Pin");
    private readonly ToolStripMenuItem _menuView = new("View in browser");
    private readonly ToolStripMenuItem _menuCompare = new("Compare with previous in browser");
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };

    public HistoryForm(HistoryStore store, RestoreService restore, AppSettings settings, Func<IReadOnlyList<string>> openPaths,
        Action<IWin32Window> showSettings)
    {
        _store = store;
        _restore = restore;
        _settings = settings;
        _openPaths = openPaths;

        Text = "MathcadVCS · Version history";
        Icon = AppIcon.Create(AppIcon.Ok);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1000, 620);
        MinimumSize = new Size(700, 400);
        Font = new Font("Segoe UI", 9f);

        _versions.Columns.Add("When", 150);
        _versions.Columns.Add("Kind", 110);
        _versions.Columns.Add("Check", 120);
        _versions.Columns.Add("Size", 70, HorizontalAlignment.Right);
        _versions.Columns.Add("Label", 170);
        _versions.Columns.Add("Notes", 300);

        // Wraps onto a second row when the window is too narrow for every button (the default size is).
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(4), WrapContents = true };
        buttons.Controls.AddRange([_open, _view, _saveAs, _restoreBtn, _compare, _reveal, _labelBtn, _pinBtn, _gitBtn, _settingsBtn, _onlyMarked]);

        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            _menuLabel, _menuPin, new ToolStripSeparator(),
            new ToolStripMenuItem("Open copy in Mathcad", null, (_, _) => OpenCopy()),
            _menuView,
            _menuCompare,
            new ToolStripMenuItem("Save copy as…", null, (_, _) => SaveCopyAs()),
            new ToolStripMenuItem("Restore to original…", null, (_, _) => RestoreSelected()),
            new ToolStripMenuItem("Show file", null, (_, _) => Reveal()),
        ]);
        menu.Opening += (_, e) => { if (SelectedVersions.Count != 1) e.Cancel = true; };
        _versions.ContextMenuStrip = menu;

        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        right.Panel1.Controls.Add(_versions);
        _detailSplit.Panel1.Controls.Add(_details);
        _detailSplit.Panel2.Controls.Add(_graphics);
        right.Panel2.Controls.Add(_detailSplit);
        _rightSplit = right;

        var rightHost = new Panel { Dock = DockStyle.Fill };
        rightHost.Controls.Add(right);
        rightHost.Controls.Add(_path);
        rightHost.Controls.Add(buttons);

        var leftHost = new Panel { Dock = DockStyle.Fill };
        leftHost.Controls.Add(_files);
        leftHost.Controls.Add(new Label { Text = "Worksheets", Dock = DockStyle.Top, Height = 22, Padding = new Padding(4, 4, 4, 0), Font = new Font(Font, FontStyle.Bold) });

        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        split.Panel1.Controls.Add(leftHost);
        split.Panel2.Controls.Add(rightHost);

        var statusStrip = new StatusStrip();
        statusStrip.Items.Add(_status);

        Controls.Add(split);
        Controls.Add(statusStrip);

        Load += (_, _) =>
        {
            split.SplitterDistance = 240;
            right.SplitterDistance = Math.Max(120, right.Height * 11 / 20);
        };

        _files.SelectedIndexChanged += (_, _) => { if (!_relabeling) LoadVersions(); };
        _versions.SelectedIndexChanged += (_, _) => UpdateSelection();
        _versions.DoubleClick += (_, _) => OpenCopy();
        _open.Click += (_, _) => OpenCopy();
        _view.Click += (_, _) => { if (SelectedVersions.Count == 2) CompareInBrowser(); else ViewInBrowser(); };
        _menuView.Click += (_, _) => ViewInBrowser();
        _menuCompare.Click += (_, _) => CompareInBrowser();
        _saveAs.Click += (_, _) => SaveCopyAs();
        _restoreBtn.Click += (_, _) => RestoreSelected();
        _compare.Click += (_, _) => CompareSelected();
        _reveal.Click += (_, _) => Reveal();
        _labelBtn.Click += (_, _) => EditLabel();
        _pinBtn.Click += (_, _) => TogglePin();
        _menuLabel.Click += (_, _) => EditLabel();
        _menuPin.Click += (_, _) => TogglePin();
        _onlyMarked.CheckedChanged += (_, _) => LoadVersions();
        _gitBtn.Click += (_, _) => ExportToGit();
        _settingsBtn.Click += (_, _) => showSettings(this);
        _versions.KeyDown += (_, e) => { if (e.KeyCode == Keys.F2) { EditLabel(); e.Handled = true; } };
        UpdateSelection();
    }

    /// <summary>A sheet's label is being replaced; the selection isn't really changing.</summary>
    private bool _relabeling;

    private TrackedFile? CurrentFile => (_files.SelectedItem as FileItem)?.File;

    private List<VersionEntry> SelectedVersions =>
        _versions.SelectedItems.Cast<ListViewItem>().Select(i => (VersionEntry)i.Tag!).ToList();

    public void Reload(TrackedFile? select = null)
    {
        var keep = select?.Key ?? CurrentFile?.Key;
        _files.BeginUpdate();
        _files.Items.Clear();
        foreach (var f in _store.ListTracked()) _files.Items.Add(ItemFor(f));
        _files.EndUpdate();
        var idx = _files.Items.Cast<FileItem>().ToList().FindIndex(i => i.File.Key == keep);
        if (idx < 0 && _files.Items.Count > 0) idx = 0;
        if (idx >= 0) _files.SelectedIndex = idx; else LoadVersions();
    }

    private FileItem ItemFor(TrackedFile f)
    {
        var versions = _store.ListVersions(f);
        var pinned = versions.Count(v => v.Pinned);
        // Mathcad reuses "Untitled:1" and so on; each unsaved sheet has its own history, told apart by date.
        var name = RestoreService.IsUntitled(f.SourcePath) && versions.Count > 0
            ? $"{f.DisplayName} of {versions[^1].Time.LocalDateTime:g}" : f.DisplayName;
        return new FileItem(f, $"{name}  ({versions.Count}{(pinned > 0 ? $", {pinned} pinned" : "")})");
    }

    /// <summary>Updates the version count shown for a sheet, without touching what is selected.</summary>
    private void Relabel(int index, TrackedFile file)
    {
        var selected = _files.SelectedIndex;
        _relabeling = true;
        try
        {
            _files.Items[index] = ItemFor(file);
            _files.SelectedIndex = selected;
        }
        finally { _relabeling = false; }
    }

    public void OnVersionStored(TrackedFile file, VersionEntry entry)
    {
        if (!Visible) return;
        var index = _files.Items.Cast<FileItem>().ToList().FindIndex(i => i.File.Key == file.Key);
        if (index < 0) Reload();
        else
        {
            Relabel(index, file);
            if (CurrentFile?.Key == file.Key) LoadVersions();
        }
        _status.Text = $"New {entry.Kind} of {file.DisplayName} at {entry.Time:T}";
    }

    private void LoadVersions()
    {
        var keepIds = SelectedVersions.Select(v => v.Id).ToHashSet();
        _versions.BeginUpdate();
        _versions.Items.Clear();
        var file = CurrentFile;
        if (file is not null)
        {
            _path.Text = file.SourcePath +
                         (file.PreviousPaths.Count > 0 ? $"   (previously {string.Join(", ", file.PreviousPaths.Reverse())})" : "") +
                         (file.CopiedFrom is not null ? $"   (started as a copy of {file.CopiedFrom})" : "");
            var all = _store.ListVersions(file);
            foreach (var v in all.Where(v => !_onlyMarked.Checked || v.Pinned || v.Label is not null))
            {
                var notes = string.Join("; ", new[] { v.Note, v.Messages.FirstOrDefault(),
                    v.RegionErrors.Count > 0 ? $"{v.RegionErrors.Count} region error(s)" : null }.Where(s => !string.IsNullOrEmpty(s)));
                var item = new ListViewItem([
                    v.Time.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    KindLabel(v.Kind),
                    StatusLabel(v.Status),
                    $"{v.Size / 1024.0:0.0} KB",
                    (v.Pinned ? "📌 " : "") + (v.Label ?? ""),
                    notes,
                ]) { Tag = v, ToolTipText = notes };
                if (!v.IsGood) item.ForeColor = AppIcon.Alert;
                else if (v.Status == ValidationStatus.DigestMismatch) item.ForeColor = Color.DarkGoldenrod;
                else if (v.Kind == VersionKind.UserSave || v.Label is not null) item.Font = new Font(_versions.Font, FontStyle.Bold);
                item.Selected = keepIds.Contains(v.Id);
                _versions.Items.Add(item);
            }
            _status.Text = (_onlyMarked.Checked ? $"{_versions.Items.Count} of {all.Count} versions shown" : $"{all.Count} versions") +
                           $" · stored in {file.Directory}";
        }
        else
        {
            _path.Text = "No worksheets tracked yet. Open or save a worksheet in Mathcad 15.";
        }
        _versions.EndUpdate();
        UpdateSelection();
    }

    private static string KindLabel(VersionKind k) => k switch
    {
        VersionKind.AutoSnapshot => "Auto snapshot",
        VersionKind.ManualSnapshot => "Manual snapshot",
        VersionKind.UserSave => "Your save",
        VersionKind.Baseline => "When opened",
        VersionKind.PreRestore => "Before restore",
        VersionKind.LiveExtract => "Save-free snapshot",
        VersionKind.MathcadAutosave => "Mathcad autosave",
        _ => k.ToString(),
    };

    private static string StatusLabel(ValidationStatus s) => s switch
    {
        ValidationStatus.Valid => "OK",
        ValidationStatus.NoDigest => "OK (no digest)",
        ValidationStatus.DigestMismatch => "OK (digest differs)",
        ValidationStatus.SchemaInvalid => "⚠ Schema errors",
        ValidationStatus.Malformed => "⚠ Corrupt",
        ValidationStatus.Unsupported => "Not checked",
        _ => s.ToString(),
    };

    private void UpdateSelection()
    {
        var sel = SelectedVersions;
        var file = CurrentFile;
        _open.Enabled = _saveAs.Enabled = _reveal.Enabled = _labelBtn.Enabled = _pinBtn.Enabled = _menuLabel.Enabled = _menuPin.Enabled = sel.Count == 1;
        _view.Enabled = sel.Count is 1 or 2 && sel.All(v => WebReader.CanShow(v.FileName));
        _view.Text = sel.Count == 2 ? "Compare in browser" : "View in browser";
        _menuView.Enabled = _menuCompare.Enabled = sel.Count == 1 && _view.Enabled;
        _pinBtn.Text = _menuPin.Text = sel is [{ Pinned: true }] ? "Unpin" : "Pin";
        _restoreBtn.Enabled = sel.Count == 1 && file is not null && !RestoreService.IsUntitled(file.SourcePath) &&
                              !_settings.IsMathcadAutosaveFile(file.SourcePath);
        _compare.Enabled = (sel.Count is 1 or 2) && File.Exists(_settings.DiffToolPath);
        _compare.Text = sel.Count == 2 ? "Open both in Worksheet Compare" : "Open in Worksheet Compare";
        if (file is null || sel.Count == 0) { _details.Text = ""; ShowGraphics([]); return; }
        if (sel.Count == 1)
        {
            var v = sel[0];
            var lines = new List<string> { $"{KindLabel(v.Kind)} · {v.Time.LocalDateTime:F} · {v.Status} · {SizeText(v)}" };
            if (v.Label is not null || v.Pinned)
                lines.Add((v.Label is null ? "" : $"Label: {v.Label}") + (v.Pinned ? (v.Label is null ? "" : " · ") + "📌 pinned (kept forever)" : ""));
            lines.AddRange(v.Messages.Select(m => "  " + m));
            if (v.RegionErrors.Count > 0) { lines.Add("Equation errors Mathcad reported at snapshot time:"); lines.AddRange(v.RegionErrors.Select(m => "  " + m)); }
            if (v.Note is { } n) lines.Add("Note: " + n);
            lines.Add("");
            var prev = _store.ListVersions(file).SkipWhile(e => e.Id != v.Id).Skip(1).FirstOrDefault();
            if (prev is null) { lines.Add("This is the oldest version."); ShowGraphics([]); }
            else
            {
                lines.Add($"Changes since the previous version ({KindLabel(prev.Kind).ToLowerInvariant()}, {prev.Time.LocalDateTime:g}):");
                var view = Diff(file, prev, v);
                lines.AddRange(view.Lines);
                ShowGraphics(view.Graphics);
            }
            _details.Text = string.Join(Environment.NewLine, lines);
        }
        else if (sel.Count == 2)
        {
            var (older, newer) = sel[0].Time <= sel[1].Time ? (sel[0], sel[1]) : (sel[1], sel[0]);
            var lines = new List<string>
            {
                $"Changes from {KindLabel(older.Kind).ToLowerInvariant()} ({older.Time.LocalDateTime:g}) to {KindLabel(newer.Kind).ToLowerInvariant()} ({newer.Time.LocalDateTime:g}):",
            };
            var view = Diff(file, older, newer);
            lines.AddRange(view.Lines);
            ShowGraphics(view.Graphics);
            _details.Text = string.Join(Environment.NewLine, lines);
        }
        else
        {
            _details.Text = $"{sel.Count} versions selected. Select one to see what it changed, or two to compare them.";
            ShowGraphics([]);
        }
    }

    private static string SizeText(VersionEntry v) =>
        v.Compressed ? $"{v.Size / 1024.0:0.0} KB ({v.StoredSize / 1024.0:0.0} KB stored)" : $"{v.Size / 1024.0:0.0} KB";

    private void ShowGraphics(IReadOnlyList<DiffItem> changes)
    {
        _graphics.ShowChanges(changes);
        var show = changes.Count > 0;
        if (_detailSplit.Panel2Collapsed == !show) return;
        _detailSplit.Panel2Collapsed = !show;
        if (!show) return;
        // Make room for the cards (about 315 px) under a readable change list, taking it from the version list.
        if (_rightSplit is { } r && r.Panel2.Height < 455)
            r.SplitterDistance = Math.Max(100, Math.Min(r.SplitterDistance, r.Height - r.SplitterWidth - 455));
        _detailSplit.SplitterDistance = Math.Max(120, _detailSplit.Height - 315); // keep the change list readable
    }

    /// <summary>The change list between two versions, cached since versions never change.</summary>
    private DiffView Diff(TrackedFile file, VersionEntry older, VersionEntry newer)
    {
        if (_diffCache.TryGetValue((older.Id, newer.Id), out var cached)) return cached;
        DiffView result;
        try
        {
            var a = WorksheetValidator.ReadWorksheetXml(_store.ReadVersion(file, older), Path.GetExtension(older.FileName));
            var b = WorksheetValidator.ReadWorksheetXml(_store.ReadVersion(file, newer), Path.GetExtension(newer.FileName));
            if (a is null || b is null) result = new(["  (Can't compare: not an XML worksheet.)"], []);
            else
            {
                var diff = WorksheetDiff.Compare(a, b);
                result = new([$"  {diff.Summary}" + (diff.Unchanged > 0 ? $" · {diff.Unchanged} unchanged" : ""), .. diff.Lines().Select(l => "  " + l)],
                    diff.GraphicChanges().ToList());
            }
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException)
        {
            result = new([$"  (Can't compare: one of these versions is not readable. {ex.Message})"], []);
        }
        if (_diffCache.Count >= 200) _diffCache.Clear(); // entries hold pictures; keep memory bounded
        _diffCache[(older.Id, newer.Id)] = result;
        return result;
    }

    private void OpenCopy()
    {
        if (CurrentFile is not { } file || SelectedVersions is not [var v]) return;
        Try(() =>
        {
            var path = _restore.MakeTempCopy(file, v);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            _status.Text = $"Opened a copy: {path}";
        });
    }

    private void ViewInBrowser()
    {
        if (CurrentFile is not { } file || SelectedVersions is not [var v] || !WebReader.CanShow(v.FileName)) return;
        Try(() =>
        {
            var path = _restore.MakeTempPage(file, v, $"{v.FileName} · {VersionName(v)}");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            _status.Text = $"Opened in your browser: {path}";
        });
    }

    private static string VersionName(VersionEntry v) => $"{v.Label ?? KindLabel(v.Kind)}, {v.Time.LocalDateTime:g}";

    /// <summary>Shows the two selected versions side by side, or the selected one next to the one before it.</summary>
    private void CompareInBrowser()
    {
        if (CurrentFile is not { } file || VersionsToCompare(file) is not var (older, newer)) return;
        Try(() =>
        {
            var path = _restore.MakeTempComparison(file, older, newer, VersionName);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            _status.Text = $"Opened in your browser: {path}";
        });
    }

    private void SaveCopyAs()
    {
        if (CurrentFile is not { } file || SelectedVersions is not [var v]) return;
        using var dlg = new SaveFileDialog
        {
            Filter = "Mathcad worksheet (*.xmcd;*.xmcdz)|*.xmcd;*.xmcdz|All files|*.*",
            FileName = $"{Path.GetFileNameWithoutExtension(v.FileName)} ({v.Time:yyyy-MM-dd HH.mm}){Path.GetExtension(v.FileName)}",
        };
        if (!RestoreService.IsUntitled(file.SourcePath)) dlg.InitialDirectory = Path.GetDirectoryName(file.SourcePath);
        if (dlg.ShowDialog(this) == DialogResult.OK)
            Try(() => { _restore.SaveCopy(file, v, dlg.FileName); _status.Text = $"Saved {dlg.FileName}"; });
    }

    private void RestoreSelected()
    {
        if (CurrentFile is not { } file || SelectedVersions is not [var v]) return;
        if (_openPaths().Any(p => string.Equals(p, file.SourcePath, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"{file.DisplayName} is open in Mathcad.\n\nClose it there first (don't save), then restore. " +
                "Otherwise Mathcad would overwrite the restored file on its next save.", "Close the worksheet first",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var warn = v.IsGood ? "" : $"\n\nWarning: this version failed its integrity check ({v.Status}).";
        if (v.Kind == VersionKind.LiveExtract)
            warn += "\n\nThis is a save-free snapshot: its equations are current as of that time, but text, plots and images " +
                    "come from an earlier version (see its note). Consider opening a copy first.";
        if (MessageBox.Show(this, $"Replace\n{file.SourcePath}\nwith the version from {v.Time.LocalDateTime:F}?\n\n" +
                "The current file is saved in history first, so you can undo this." + warn,
                "Restore version", MessageBoxButtons.OKCancel, v.IsGood ? MessageBoxIcon.Question : MessageBoxIcon.Warning) != DialogResult.OK) return;
        Try(() =>
        {
            _restore.RestoreToOriginal(file, v);
            _status.Text = $"Restored {file.DisplayName} to {v.Time.LocalDateTime:T}";
            LoadVersions();
        });
    }

    /// <summary>The two selected versions, or the selected one and the one before it; null (and says so) if there is none.</summary>
    private (VersionEntry Older, VersionEntry Newer)? VersionsToCompare(TrackedFile file)
    {
        var sel = SelectedVersions;
        if (sel.Count == 2) return sel[0].Time <= sel[1].Time ? (sel[0], sel[1]) : (sel[1], sel[0]);
        if (sel.Count != 1) return null;
        if (_store.ListVersions(file).SkipWhile(e => e.Id != sel[0].Id).Skip(1).FirstOrDefault() is { } prev) return (prev, sel[0]);
        _status.Text = "This is the oldest version; nothing to compare with.";
        return null;
    }

    private void CompareSelected()
    {
        if (CurrentFile is not { } file || VersionsToCompare(file) is not var (older, newer)) return;
        Try(() =>
        {
            var left = _restore.MakeTempCopy(file, older);
            var right = _restore.MakeTempCopy(file, newer);
            Process.Start(new ProcessStartInfo(_settings.DiffToolPath)
            {
                ArgumentList = { left, right },
                WorkingDirectory = Path.GetDirectoryName(_settings.DiffToolPath)!,
                UseShellExecute = false,
            });
        });
    }

    private void EditLabel()
    {
        if (CurrentFile is not { } file || SelectedVersions is not [var v]) return;
        using var dlg = new LabelDialog($"the {KindLabel(v.Kind).ToLowerInvariant()} from {v.Time.LocalDateTime:g}", v.Label, v.Pinned);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Annotate(file, v, dlg.LabelText, dlg.Pinned);
    }

    private void TogglePin()
    {
        if (CurrentFile is not { } file || SelectedVersions is not [var v]) return;
        Annotate(file, v, v.Label, !v.Pinned);
    }

    private void Annotate(TrackedFile file, VersionEntry v, string? label, bool pinned)
    {
        Try(() =>
        {
            var updated = _store.Annotate(file, v.Id, label, pinned)
                          ?? throw new InvalidOperationException("That version no longer exists (it may have been cleaned up).");
            Log.Info($"Annotated {file.SourcePath} {v.Id}: label={updated.Label ?? "(none)"}, pinned={updated.Pinned}");
            Reload(file); // reloads the versions and the pinned count in the file list
            _status.Text = updated.Pinned ? $"Pinned {updated.Label ?? v.Id}" : updated.Label is null ? "Label removed" : $"Labeled \"{updated.Label}\"";
            foreach (ListViewItem item in _versions.Items) item.Selected = ((VersionEntry)item.Tag!).Id == v.Id;
        });
    }

    private void ExportToGit()
    {
        if (CurrentFile is not { } file) return;
        using var dlg = new GitExportDialog(_store, _settings, file);
        dlg.ShowDialog(this);
    }

    private void Reveal()
    {
        if (CurrentFile is not { } file || SelectedVersions is not [var v]) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_store.VersionPath(file, v)}\"") { UseShellExecute = true });
    }

    private void Try(Action a)
    {
        try { a(); }
        catch (Exception ex)
        {
            Log.Error("History action failed", ex);
            MessageBox.Show(this, ex.Message, "MathcadVCS", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private sealed record FileItem(TrackedFile File, string Label)
    {
        public override string ToString() => Label;
    }
}
