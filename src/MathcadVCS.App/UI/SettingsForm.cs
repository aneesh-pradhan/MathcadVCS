using MathcadVCS.Core;

namespace MathcadVCS.App.UI;

/// <summary>
/// Edits a copy of the settings. On OK, <see cref="Result"/> holds the new settings (already checked, and any
/// cleanup a lower version limit causes already confirmed) for the caller to apply.
/// </summary>
internal sealed class SettingsForm : Form
{
    private const int FieldWidth = 360;

    private readonly HistoryStore _store;
    private readonly AppSettings _original;

    private readonly NumericUpDown _autoSnapshot = Number(AppSettings.MinAutoSnapshotSeconds, AppSettings.MaxAutoSnapshotSeconds, 15);
    private readonly Label _autoSnapshotHint = Hint("");
    private readonly NumericUpDown _poll = Number(AppSettings.MinPollSeconds, AppSettings.MaxPollSeconds, 1);
    private readonly ComboBox _method = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = FieldWidth };
    private readonly CheckBox _paused = Check("Pause automatic snapshots (saves are still captured)");
    private readonly CheckBox _warn = Check("Warn about equation errors, and back up the sheet immediately");
    private readonly NumericUpDown _maxVersions = Number(AppSettings.MinVersionsPerFile, AppSettings.MaxVersionsPerFileLimit, 100);
    private readonly TextBox _historyDir = new() { Width = FieldWidth };
    private readonly TextBox _mathcadDir = new() { Width = FieldWidth };
    private readonly TextBox _autosaveDir = new() { Width = FieldWidth };
    private readonly CheckBox _startup = Check("Start MathcadVCS when I sign in to Windows");
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(560, 0), Padding = new Padding(0, 6, 0, 0) };

    private static readonly (string Label, SnapshotMethod Method)[] Methods =
    [
        ("Automatic: save-free while a sheet has equation errors", SnapshotMethod.Auto),
        ("Always save a full copy through Mathcad", SnapshotMethod.SaveCopy),
        ("Always save-free (equations only; never asks Mathcad to save)", SnapshotMethod.SaveFree),
    ];

    public AppSettings? Result { get; private set; }
    public bool StartWithWindows => _startup.Checked;
    /// <summary>True when the user agreed to delete versions over a lowered limit now.</summary>
    public bool PruneNow { get; private set; }

    public SettingsForm(AppSettings current, HistoryStore store, bool startWithWindows)
    {
        _store = store;
        _original = current.Clone();
        Text = "MathcadVCS settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcon.Create(AppIcon.Ok);
        Font = new Font("Segoe UI", 9f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        foreach (var (label, _) in Methods) _method.Items.Add(label);

        var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };

        root.Controls.Add(Section("Snapshots",
            Row("Auto-snapshot every", Inline(_autoSnapshot, new Label { Text = "seconds", AutoSize = true, Padding = new Padding(0, 4, 0, 0) }, _autoSnapshotHint)),
            Row("", Hint("A sheet is snapshotted at most this often, and only while it has unsaved changes.")),
            Row("Check Mathcad every", Inline(_poll, new Label { Text = "seconds", AutoSize = true, Padding = new Padding(0, 4, 0, 0) })),
            Row("Snapshot method", _method),
            Row("", _paused),
            Row("", _warn)));

        root.Controls.Add(Section("Storage",
            Row("Keep up to", Inline(_maxVersions, new Label { Text = "versions per worksheet", AutoSize = true, Padding = new Padding(0, 4, 0, 0) })),
            Row("", Hint("Only unpinned automatic snapshots and Mathcad autosave copies are removed. Your saves, manual " +
                         "snapshots and pinned versions are always kept.")),
            Row("History folder", Inline(_historyDir, BrowseButton(_historyDir, "Choose where versions are stored"))),
            Row("", Hint("Leave empty for the default folder. A new folder starts an empty history after a restart; " +
                         "versions already stored stay in the old folder."))));
        _historyDir.PlaceholderText = Path.Combine(AppSettings.DataDir, "history");

        root.Controls.Add(Section("Mathcad",
            Row("Mathcad 15 folder", Inline(_mathcadDir, BrowseButton(_mathcadDir, "Choose the folder that contains mathcad.exe"))),
            Row("Autosave folder", Inline(_autosaveDir, BrowseButton(_autosaveDir, "Choose Mathcad's autosave folder"))),
            Row("", Hint("Files Mathcad writes to its autosave folder are copied into the history."))));

        root.Controls.Add(_startup);
        root.Controls.Add(_status);

        var ok = new Button { Text = "OK", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var defaults = new Button { Text = "Restore defaults", AutoSize = true };
        var buttons = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.Controls.Add(defaults);
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        root.Controls.Add(buttons);
        Controls.Add(root);

        // Give the sections one common width.
        var boxes = root.Controls.OfType<GroupBox>().ToList();
        var width = boxes.Max(b => b.PreferredSize.Width);
        foreach (var b in boxes) b.MinimumSize = new Size(width, 0);
        root.Layout += (_, _) => buttons.Width = root.ClientSize.Width - buttons.Margin.Horizontal;

        AcceptButton = ok;
        CancelButton = cancel;

        Fill(current);
        _startup.Checked = startWithWindows;

        _autoSnapshot.ValueChanged += (_, _) => UpdateHints();
        _mathcadDir.TextChanged += (_, _) => ShowCheck();
        _autosaveDir.TextChanged += (_, _) => ShowCheck();
        _historyDir.TextChanged += (_, _) => ShowCheck();
        defaults.Click += (_, _) => { Fill(new AppSettings()); ShowCheck(); };
        ok.Click += (_, _) => Accept();
        UpdateHints();
        ShowCheck();
    }

    private void Fill(AppSettings s)
    {
        _autoSnapshot.Value = s.AutoSnapshotSeconds;
        _poll.Value = s.PollSeconds;
        _method.SelectedIndex = Math.Max(0, Array.FindIndex(Methods, m => m.Method == s.SnapshotMethod));
        _paused.Checked = s.AutoSnapshotPaused;
        _warn.Checked = s.WarnOnEquationErrors;
        _maxVersions.Value = s.MaxVersionsPerFile;
        _historyDir.Text = s.HistoryDir;
        _mathcadDir.Text = s.MathcadDir;
        _autosaveDir.Text = s.MathcadAutosaveDir;
    }

    private AppSettings Edited()
    {
        var s = _original.Clone(); // keeps settings this window doesn't show (e.g. the last Git export folder)
        s.AutoSnapshotSeconds = (int)_autoSnapshot.Value;
        s.PollSeconds = (int)_poll.Value;
        s.SnapshotMethod = Methods[Math.Max(0, _method.SelectedIndex)].Method;
        s.AutoSnapshotPaused = _paused.Checked;
        s.WarnOnEquationErrors = _warn.Checked;
        s.MaxVersionsPerFile = (int)_maxVersions.Value;
        s.HistoryDir = _historyDir.Text;
        s.MathcadDir = _mathcadDir.Text;
        s.MathcadAutosaveDir = _autosaveDir.Text;
        return s.Normalize();
    }

    private void UpdateHints()
    {
        var secs = (int)_autoSnapshot.Value;
        _autoSnapshotHint.Text = secs < 60 ? "" : secs % 60 == 0 ? $"({secs / 60} min)" : $"({secs / 60} min {secs % 60} s)";
    }

    private void ShowCheck()
    {
        var s = Edited();
        var problems = s.Problems();
        var notes = problems.Count > 0 ? problems : s.Warnings();
        _status.ForeColor = problems.Count > 0 ? Color.Firebrick : SystemColors.GrayText;
        _status.Text = string.Join("\n", notes);
        _status.Visible = notes.Count > 0;
    }

    private void Accept()
    {
        var s = Edited();
        if (s.Problems() is { Count: > 0 } problems)
        {
            MessageBox.Show(this, string.Join("\n", problems), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (s.HistoryDir.Length > 0)
        {
            try { Directory.CreateDirectory(s.HistoryDir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                MessageBox.Show(this, $"The history folder can't be used: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        if (s.MaxVersionsPerFile < _original.MaxVersionsPerFile)
        {
            int count;
            UseWaitCursor = true;
            try { count = _store.CountPrunable(s.MaxVersionsPerFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("Counting versions over the new limit failed", ex);
                count = -1;
            }
            finally { UseWaitCursor = false; }

            if (count > 0)
            {
                var answer = MessageBox.Show(this,
                    $"Keeping {s.MaxVersionsPerFile:N0} versions per worksheet removes {count:N0} older automatic snapshot(s) " +
                    "now. They can't be recovered.\n\nYes: remove them now.\nNo: keep them for now; each worksheet is " +
                    "trimmed the next time it gets a new version.",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer == DialogResult.Cancel) return;
                PruneNow = answer == DialogResult.Yes;
            }
        }

        Result = s;
        DialogResult = DialogResult.OK;
        Close();
    }

    private static NumericUpDown Number(int min, int max, int step) =>
        new() { Minimum = min, Maximum = max, Increment = step, Width = 90, ThousandsSeparator = true, TextAlign = HorizontalAlignment.Right };

    private static CheckBox Check(string text) => new() { Text = text, AutoSize = true };

    private static Label Hint(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(FieldWidth + 90, 0), ForeColor = SystemColors.GrayText, Padding = new Padding(0, 4, 0, 0) };

    private static FlowLayoutPanel Inline(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        p.Controls.AddRange(controls);
        return p;
    }

    private static (string, Control) Row(string label, Control field) => (label, field);

    private static GroupBox Section(string title, params (string Label, Control Field)[] rows)
    {
        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(4) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var (label, field) in rows)
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 0, 0) });
            table.Controls.Add(field);
        }
        var box = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8), Margin = new Padding(0, 0, 0, 10) };
        box.Controls.Add(table);
        return box;
    }

    private Button BrowseButton(TextBox target, string description)
    {
        var b = new Button { Text = "Browse…", AutoSize = true, Margin = new Padding(6, 0, 0, 0) };
        b.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = description, UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(target.Text)) dlg.InitialDirectory = target.Text;
            if (dlg.ShowDialog(this) == DialogResult.OK) target.Text = dlg.SelectedPath;
        };
        return b;
    }
}
