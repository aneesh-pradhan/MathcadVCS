using MathcadVCS.App;
using MathcadVCS.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace XmcdHistory;

/// <summary>Exports one worksheet's history into a Git repository, as dated commits with the equation changes.</summary>
public sealed partial class GitExportDialog : ContentDialog
{
    private readonly GitExporter _exporter;
    private readonly AppSettings _settings;
    private readonly TrackedFile _file;
    private readonly WindowId _window;
    private CancellationTokenSource? _export; // set while exporting
    private int _remoteChecks; // tells a finished check whether the folder was changed meanwhile
    private bool _hasRemote;
    private string _exportedTo = "";

    public GitExportDialog(HistoryStore store, AppSettings settings, TrackedFile file, WindowId window)
    {
        (_exporter, _settings, _file, _window) = (new GitExporter(store), settings, file, window);
        InitializeComponent();
        Title = $"Export {file.DisplayName} to Git";
        Selection.SelectedIndex = (int)settings.GitExportSelection;
        Folder.Text = settings.LastGitExportDir is { Length: > 0 } last ? last
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mathcad history");
        Unloaded += (_, _) => _export?.Cancel(); // the window was closed
        Loaded += async (_, _) =>
        {
            _ = CheckRemoteAsync(); // the text set above doesn't count as a change
            if (await Task.Run(() => GitExporter.IsGitAvailable())) return;
            IsPrimaryButtonEnabled = false;
            Say(InfoBarSeverity.Error, "Git was not found", "Install Git for Windows (git-scm.com), then restart XmcdHistory.");
        };
    }

    private async void OnFolderChanged(object sender, TextChangedEventArgs e)
    {
        Status.IsOpen = false; // it was about the last folder
        await CheckRemoteAsync();
    }

    private async Task CheckRemoteAsync()
    {
        var (check, folder) = (++_remoteChecks, Folder.Text.Trim());
        (_hasRemote, Push.IsEnabled) = (false, false); // until it is known where a push would go
        await Task.Delay(200); // still typing?
        if (check != _remoteChecks) return;
        var remote = await Task.Run(() =>
        {
            try { return Path.IsPathFullyQualified(folder) ? _exporter.DescribeRemote(folder) : null; }
            catch (Exception ex) when (ex is IOException or ArgumentException or GitException) { return null; }
        });
        if (check != _remoteChecks) return;
        _hasRemote = remote is not null;
        Push.IsEnabled = _hasRemote && _export is null;
        // Only for the repository it was chosen for: another one may be public.
        Push.IsChecked = _hasRemote && _settings.GitExportPush && string.Equals(folder, _settings.LastGitExportDir, StringComparison.OrdinalIgnoreCase);
        Remote.Text = remote is null ? "No remote in this folder yet: pushing needs one (git remote add origin <url>)." : $"Remote: {remote}";
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker(_window) { Title = "Choose the folder for the Git repository" };
            if (Directory.Exists(Folder.Text)) picker.SuggestedStartFolder = Folder.Text;
            if (await picker.PickSingleFolderAsync() is { } picked) Folder.Text = picked.Path;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Choosing a folder failed", ex);
            Say(InfoBarSeverity.Error, "The folder could not be chosen", ex.Message);
        }
    }

    private async void OnExport(ContentDialog sender, ContentDialogButtonClickEventArgs e)
    {
        e.Cancel = true; // stay open, to show how it went
        if (_export is not null) return;
        var folder = Folder.Text.Trim();
        if (!Path.IsPathFullyQualified(folder))
        {
            Say(InfoBarSeverity.Error, "Choose a full folder path", @"For example: C:\Users\you\Documents\Mathcad history");
            return;
        }
        var options = new GitExportOptions(folder, (ExportSelection)Math.Max(0, Selection.SelectedIndex), Push.IsEnabled && Push.IsChecked == true);
        Remember(options);

        using var stop = _export = new CancellationTokenSource();
        SetBusy(true);
        var progress = new Progress<string>(s => { if (_export is not null) Say(InfoBarSeverity.Informational, "", s); });
        try
        {
            var result = await Task.Run(() => _exporter.Export(_file, options, progress, stop.Token));
            Log.Info($"Git export of {_file.SourcePath} to {result.RepoDir}: {result.Summary}");
            _export = null;
            _exportedTo = folder;
            Say(InfoBarSeverity.Success, "Exported", result.Summary, canOpen: true);
        }
        catch (OperationCanceledException)
        {
            _export = null;
            Say(InfoBarSeverity.Informational, "Stopped", "The commits made so far are kept. Export again to continue.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error($"Git export of {_file.SourcePath} failed", ex);
            _export = null;
            Say(InfoBarSeverity.Error, "The export failed", ex.Message);
        }
        finally
        {
            _export = null;
            SetBusy(false);
        }
        await CheckRemoteAsync();
    }

    /// <summary>Keeps the choices for next time.</summary>
    private void Remember(GitExportOptions options)
    {
        (_settings.LastGitExportDir, _settings.GitExportSelection, _settings.GitExportPush) = (options.RepoDir, options.Selection, options.Push);
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Saving the export choices failed", ex); }
    }

    private void SetBusy(bool busy)
    {
        IsPrimaryButtonEnabled = Folder.IsEnabled = Browse.IsEnabled = Selection.IsEnabled = !busy;
        Push.IsEnabled = !busy && _hasRemote;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CloseButtonText = busy ? "Stop" : "Close";
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs e)
    {
        if (_export is not { } export) return;
        export.Cancel(); // takes effect between commits, so none is left half made
        e.Cancel = true;
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) => Shell.OpenFolder(_exportedTo);

    private void Say(InfoBarSeverity severity, string title, string text, bool canOpen = false)
    {
        OpenFolder.Visibility = canOpen ? Visibility.Visible : Visibility.Collapsed;
        (Status.Severity, Status.Title, Status.Message, Status.IsOpen) = (severity, title, text, true);
    }
}
