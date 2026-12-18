using MathcadVCS.Core;

namespace MathcadVCS.App.UI;

/// <summary>Exports one worksheet's history into a Git repository, as dated commits with the equation changes.</summary>
internal sealed class GitExportDialog : Form
{
    private readonly HistoryStore _store;
    private readonly AppSettings _settings;
    private readonly TrackedFile _file;
    private readonly TextBox _folder = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, Width = 420 };
    private readonly Button _browse = new() { Text = "Browse…", AutoSize = true };
    private readonly RadioButton _savesOnly = new() { Text = "Your saves, the file as first opened, manual snapshots, and labeled or pinned versions", AutoSize = true };
    private readonly RadioButton _all = new() { Text = "Every version, automatic snapshots included", AutoSize = true };
    private readonly CheckBox _push = new() { Text = "Push to the repository's remote afterwards", AutoSize = true };
    private readonly Label _remote = new() { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = SystemColors.GrayText, Padding = new Padding(18, 0, 0, 0) };
    private readonly Label _status = new() { AutoSize = false, Height = 54, Dock = DockStyle.Fill };
    private readonly Button _export = new() { Text = "Export", AutoSize = true };
    private readonly Button _close = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
    private CancellationTokenSource? _cts;

    public GitExportDialog(HistoryStore store, AppSettings settings, TrackedFile file)
    {
        _store = store;
        _settings = settings;
        _file = file;
        Text = $"Export {file.DisplayName} to Git";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void Row(Control c, int span = 2) { layout.Controls.Add(c); layout.SetColumnSpan(c, span); }

        Row(new Label
        {
            Text = "Each version becomes a commit of the worksheet, dated when it was made, with the equations that changed " +
                   "in the message. Labeled versions get a tag. Exporting again adds only newer versions. An existing " +
                   "repository is fine: only the worksheet (and a .gitattributes entry) is committed.",
            MaximumSize = new Size(520, 0), AutoSize = true, Padding = new Padding(0, 0, 0, 8),
        });
        Row(new Label { Text = "Repository folder (created and initialized if needed):", AutoSize = true });
        layout.Controls.Add(_folder);
        layout.Controls.Add(_browse);
        Row(new Label { Text = "Versions to export:", AutoSize = true, Padding = new Padding(0, 8, 0, 0) });
        Row(_savesOnly);
        Row(_all);
        Row(new Panel { Height = 6 });
        Row(_push);
        Row(_remote);
        Row(_status);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([_close, _export]);
        Row(buttons);
        Controls.Add(layout);
        AcceptButton = _export;
        CancelButton = _close;

        _folder.Text = settings.LastGitExportDir is { Length: > 0 } last
            ? last
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mathcad history");
        (_settings.GitExportSelection == ExportSelection.All ? _all : _savesOnly).Checked = true;
        _push.Checked = settings.GitExportPush;

        _browse.Click += (_, _) => Browse();
        _folder.TextChanged += (_, _) => UpdateRemote();
        _export.Click += async (_, _) => await ExportAsync();
        FormClosing += (_, e) =>
        {
            if (_cts is null) return;
            _cts.Cancel(); // stops between commits; never leaves a half-made commit
            e.Cancel = true;
        };

        if (!GitExporter.IsGitAvailable())
        {
            _status.Text = "Git was not found. Install Git for Windows (git-scm.com) and make sure \"git\" is on PATH, then try again.";
            _status.ForeColor = Color.Firebrick;
            _export.Enabled = false;
        }
        UpdateRemote();
    }

    private void Browse()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose (or create) the folder for the Git repository",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = Directory.Exists(_folder.Text) ? _folder.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _folder.Text = dlg.SelectedPath;
    }

    private void UpdateRemote()
    {
        string? remote = null;
        try { remote = new GitExporter(_store).DescribeRemote(_folder.Text); }
        catch (Exception ex) when (ex is IOException or ArgumentException or GitException) { }
        _remote.Text = remote is null ? "No remote in this folder yet: pushing needs one (git remote add origin <url>)." : $"Remote: {remote}";
        _push.Enabled = remote is not null;
        if (remote is null) _push.Checked = false;
    }

    private async Task ExportAsync()
    {
        var folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
        {
            Show("Choose a full folder path, e.g. C:\\Users\\you\\Documents\\Mathcad history.", error: true);
            return;
        }
        var options = new GitExportOptions(folder, _all.Checked ? ExportSelection.All : ExportSelection.SavesAndLabeled, _push.Checked && _push.Enabled);
        _settings.LastGitExportDir = folder;
        _settings.GitExportSelection = options.Selection;
        _settings.GitExportPush = _push.Checked;
        try { _settings.Save(); } catch (IOException) { }

        _cts = new CancellationTokenSource();
        _export.Enabled = _browse.Enabled = _folder.Enabled = false;
        _close.Text = "Stop";
        var progress = new Progress<string>(s => Show(s));
        try
        {
            var token = _cts.Token;
            var result = await Task.Run(() => new GitExporter(_store).Export(_file, options, progress, token), token);
            Log.Info($"Git export of {_file.SourcePath} to {result.RepoDir}: {result.Summary}");
            Show(result.Summary + $"\r\nRepository: {result.RepoDir}");
        }
        catch (OperationCanceledException)
        {
            Show("Stopped. The commits made so far are kept; export again to continue.");
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Warn($"Git export of {_file.SourcePath} failed: {ex.Message}");
            Show(ex.Message, error: true);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _export.Enabled = _browse.Enabled = _folder.Enabled = true;
            _close.Text = "Close";
            UpdateRemote();
        }
    }

    private void Show(string text, bool error = false)
    {
        _status.Text = text;
        _status.ForeColor = error ? Color.Firebrick : SystemColors.ControlText;
    }
}
