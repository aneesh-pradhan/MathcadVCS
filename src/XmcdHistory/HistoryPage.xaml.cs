using System.Diagnostics;
using MathcadVCS.App;
using MathcadVCS.App.Services;
using MathcadVCS.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;

namespace XmcdHistory;

/// <summary>Worksheets, their versions, and what the selected version changed (or how two selected ones differ).</summary>
public sealed partial class HistoryPage : Page
{
    private readonly HistoryStore _store;
    private readonly RestoreService _restore;
    private readonly AppSettings _settings;
    private readonly Func<IReadOnlyList<string>> _openPaths;
    private readonly Action _showSettings;
    private readonly WindowId _window;
    private readonly VersionComparer _comparer;
    private List<SheetRow> _allSheets = [];
    private bool _loading;     // lists are being filled; the selection isn't really changing
    private int _detailsShown; // tells a finished comparison whether another version was selected meanwhile
    private string? _detailsOf; // what the details are of, so that a new snapshot elsewhere leaves them alone

    public HistoryPage(HistoryStore store, RestoreService restore, AppSettings settings, Func<IReadOnlyList<string>> openPaths,
        Action showSettings, WindowId window)
    {
        (_store, _restore, _settings, _openPaths, _showSettings, _window) = (store, restore, settings, openPaths, showSettings, window);
        _comparer = new VersionComparer(store);
        InitializeComponent();
    }

    private TrackedFile? CurrentFile => (Sheets.SelectedItem as SheetRow)?.File;

    /// <summary>Newest first.</summary>
    private List<VersionEntry> Selected =>
        Versions.SelectedItems.OfType<VersionRow>().Select(r => r.Version).OrderByDescending(v => v.Time).ToList();

    public void ShowServiceStatus(string status)
    {
        ServiceStatus.Text = status;
        ShowDetails(); // Mathcad may have been found
        UpdateFolderButtons();
    }

    public void Reload(TrackedFile? select = null)
    {
        _allSheets = _store.ListTracked().Select(f => new SheetRow(f, _store.ListVersions(f))).ToList();
        if (select is not null && _allSheets.Find(s => s.File.Key == select.Key) is { } row && !Matches(row)) Search.Text = "";
        FillSheets(select?.Key ?? CurrentFile?.Key);
    }

    private void OnSettings(object sender, RoutedEventArgs e) => _showSettings();

    /// <summary>A setting changed: the buttons that depend on the Mathcad folders may too.</summary>
    public void OnSettingsChanged()
    {
        ShowDetails();
        UpdateFolderButtons();
    }

    public void OnVersionStored() => Reload();

    private bool Matches(SheetRow row) => row.Path.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);

    private void FillSheets(string? keep)
    {
        var before = CurrentFile?.Key;
        var rows = _allSheets.Where(Matches).ToList();
        _loading = true;
        Sheets.ItemsSource = rows;
        Sheets.SelectedItem = rows.Find(r => r.File.Key == keep) ?? rows.FirstOrDefault();
        _loading = false;
        FillVersions(CurrentFile?.Key == before ? SelectedIds() : []);
    }

    private HashSet<string> SelectedIds() => Selected.Select(v => v.Id).ToHashSet();

    /// <param name="keep">Versions to select; if none is there, the newest one.</param>
    private void FillVersions(HashSet<string> keep)
    {
        var rows = CurrentFile is not { } file ? [] : _store.ListVersions(file)
            .Where(v => OnlyMarked.IsChecked != true || v.Pinned || v.Label is not null).Select(v => new VersionRow(v)).ToList();
        _loading = true;
        VersionGroups.Source = rows.GroupBy(r => r.Version.Time.LocalDateTime.Date)
            .Select(g => new VersionGroup(VersionText.Day(g.Key, DateTime.Now), g)).ToList();
        Versions.SelectedItems.Clear();
        var select = rows.Where(r => keep.Contains(r.Version.Id)).ToList();
        if (select.Count == 0) select = rows.Take(1).ToList();
        foreach (var row in select) Versions.SelectedItems.Add(row);
        if (select.Count > 0) Versions.ScrollIntoView(select[0]);
        _loading = false;
        ShowDetails();
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => FillSheets(CurrentFile?.Key);
    private void OnSheetSelected(object sender, SelectionChangedEventArgs e) { if (!_loading) FillVersions([]); }
    private void OnFilterChanged(object sender, RoutedEventArgs e) => FillVersions(SelectedIds());
    private void OnVersionSelected(object sender, SelectionChangedEventArgs e) { if (!_loading) ShowDetails(); }

    private void OnVersionDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not VersionRow) return; // the empty space or a heading
        if (MathcadLauncher.CanOpen(_settings)) OpenCopy(); else OnView(sender, e);
    }

    private void OnVersionRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is VersionRow row && !Versions.SelectedItems.Contains(row)) Versions.SelectedItem = row;
    }

    private void OnVersionMenuOpening(object? sender, object e)
    {
        var one = Selected is [_];
        foreach (var item in VersionMenu.Items) item.IsEnabled = one;
        if (Selected is not [var v]) return;
        MenuView.IsEnabled = MenuCompare.IsEnabled = WebReader.CanShow(v.FileName);
        MenuOpen.IsEnabled = OpenButton.IsEnabled;
        MenuRestore.IsEnabled = RestoreButton.IsEnabled;
        MenuPin.Text = PinButton.Label;
    }

    private void UpdateFolderButtons()
    {
        var (file, count) = (CurrentFile, Selected.Count);
        OpenButton.IsEnabled = count == 1 && MathcadLauncher.CanOpen(_settings);
        RestoreButton.IsEnabled = count == 1 && file is not null && !RestoreService.IsUntitled(file.SourcePath) && !_settings.IsMathcadAutosaveFile(file.SourcePath);
        CompareButton.IsEnabled = count is 1 or 2 && File.Exists(_settings.DiffToolPath);
    }

    private async void ShowDetails()
    {
        var (file, sel) = (CurrentFile, Selected);
        var mathcad = _allSheets.Count > 0 || MathcadLauncher.CanOpen(_settings); // only matters while there is nothing to show
        var key = string.Join("|", sel.Select(v => $"{v.Id} {v.Label} {v.Pinned}").Prepend($"{file?.SourcePath} {_allSheets.Count > 0} {mathcad}"));
        if (key == _detailsOf) return;
        _detailsOf = key;
        var shown = ++_detailsShown;
        var one = sel.Count == 1;
        LabelButton.IsEnabled = PinButton.IsEnabled = SaveButton.IsEnabled = RevealButton.IsEnabled = one;
        ViewButton.IsEnabled = sel.Count is 1 or 2 && sel.All(v => WebReader.CanShow(v.FileName));
        ViewButton.Label = sel.Count == 2 ? "Compare" : "View";
        ToolTipService.SetToolTip(ViewButton, sel.Count == 2 ? "Show both versions side by side in your browser" : "Show this version in your browser, without Mathcad");
        PinButton.Label = sel is [{ Pinned: true }] ? "Unpin" : "Pin";
        GitButton.IsEnabled = file is not null;
        UpdateFolderButtons();

        Changes.ItemsSource = null;
        Pictures.ItemsSource = null;
        Problems.IsOpen = Message.IsOpen = false; // what it said was about the last selection
        Busy.Visibility = Visibility.Collapsed;
        Welcome.Visibility = _allSheets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FindMathcad.Visibility = mathcad ? Visibility.Collapsed : Visibility.Visible;
        ChangesTitle.Text = ChangesSummary.Text = Facts.Text = Location.Text = "";
        DetailScroll.ChangeView(null, 0, null, disableAnimation: true);

        if (file is null || sel.Count == 0)
        {
            Heading.Text = file is not null ? "No versions to show" : _allSheets.Count > 0 ? "No worksheet matches" : "No worksheets yet";
            Facts.Text = file is not null ? "" : _allSheets.Count > 0 ? "Try another search."
                : mathcad ? "Open or save a worksheet in Mathcad 15 and its versions appear here."
                : "Mathcad 15 was not found on this PC. XmcdHistory records worksheets while you work on them in Mathcad 15.\n" +
                  "Without it, you can still view and compare worksheet files.";
            return;
        }
        Location.Text = file.SourcePath +
            (file.PreviousPaths.Count > 0 ? $"\nPreviously {string.Join(", ", file.PreviousPaths.Reverse())}" : "") +
            (file.CopiedFrom is not null ? $"\nStarted as a copy of {file.CopiedFrom}" : "");

        VersionEntry? older;
        var since = "";
        if (one)
        {
            var v = sel[0];
            Heading.Text = v.Label ?? VersionText.Kind(v.Kind);
            Facts.Text = string.Join(" · ", new[] { v.Label is null ? null : VersionText.Kind(v.Kind), $"{v.Time.LocalDateTime:F}", VersionText.Size(v),
                VersionText.Status(v.Status), v.Pinned ? "pinned" : null }.OfType<string>()) + (v.Note is { } note ? $"\n{note}" : "");
            ShowProblems(v);
            older = VersionComparer.Previous(_store.ListVersions(file), v);
            ChangesTitle.Text = older is null ? "This is the oldest version" : "Changes since the previous version";
            if (older is not null) since = VersionText.Name(older) + "\n";
        }
        else if (sel.Count == 2)
        {
            older = sel[1];
            Heading.Text = "Two versions compared";
            Facts.Text = $"From {VersionText.Name(older)}\nto {VersionText.Name(sel[0])}";
            ChangesTitle.Text = "Changes";
        }
        else
        {
            Heading.Text = $"{sel.Count} versions selected";
            Facts.Text = "Select one to see what it changed, or two to compare them.";
            return;
        }
        if (older is null) return;

        try
        {
            var comparing = Task.Run(() => _comparer.Compare(file, older, sel[0]));
            if (await Task.WhenAny(comparing, Task.Delay(300)) != comparing && shown == _detailsShown) Busy.Visibility = Visibility.Visible;
            var (diff, problem) = await comparing;
            if (shown != _detailsShown) return;
            Busy.Visibility = Visibility.Collapsed;
            ChangesSummary.Text = since + (diff is null ? problem : diff.Summary + (diff.Unchanged > 0 ? $" · {diff.Unchanged} unchanged" : ""));
            if (diff is null) return;
            Changes.ItemsSource = diff.Rows().Select(r => new ChangeLine(r)).ToList();
            var cards = new List<PictureCard>();
            foreach (var change in diff.GraphicChanges())
            {
                cards.Add(await PictureLoader.CardAsync(change));
                if (shown != _detailsShown) return;
            }
            Pictures.ItemsSource = cards;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Showing changes failed", ex);
            if (shown != _detailsShown) return;
            Busy.Visibility = Visibility.Collapsed;
            Say(InfoBarSeverity.Error, $"The changes could not be shown: {ex.Message}");
        }
    }

    private void ShowProblems(VersionEntry v)
    {
        var lines = v.Messages.Concat(v.RegionErrors).ToList();
        if (lines.Count == 0 && v.IsGood) return;
        (Problems.Severity, Problems.Title) = v.IsDamaged ? (InfoBarSeverity.Error, "This version is damaged")
            : v.RegionErrors.Count > 0 ? (InfoBarSeverity.Warning, "Mathcad reported equation errors when this was taken")
            : (InfoBarSeverity.Informational, v.IsUncheckable ? "This file type can't be checked for damage" : "Integrity check");
        Problems.Message = string.Join("\n", lines.Take(8)) + (lines.Count > 8 ? $"\n…and {lines.Count - 8} more" : "");
        Problems.IsOpen = true;
    }

    private void Say(InfoBarSeverity severity, string text) => (Message.Severity, Message.Message, Message.IsOpen) = (severity, text, true);

    /// <summary>Runs an action the user asked for and says how it went.</summary>
    /// <param name="action">Returns what to tell the user, or null for nothing.</param>
    private async Task Try(Func<Task<string?>> action)
    {
        try
        {
            if (await action() is { } done) Say(InfoBarSeverity.Success, done);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("History action failed", ex);
            Say(InfoBarSeverity.Error, ex.Message);
        }
    }

    private void Do(Func<string?> action) => _ = Try(() => Task.FromResult(action()));

    /// <returns>True if the user chose <paramref name="yes"/>.</returns>
    private async Task<bool> Ask(string title, object content, string? yes, string no = "Cancel", ContentDialogButton defaultButton = ContentDialogButton.Primary) =>
        await new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title, Content = content, PrimaryButtonText = yes ?? "", CloseButtonText = no,
            DefaultButton = yes is null ? ContentDialogButton.Close : defaultButton, RequestedTheme = ActualTheme,
        }.ShowAsync() == ContentDialogResult.Primary;

    private static TextBlock Wrapped(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private void OnOpenCopy(object sender, RoutedEventArgs e) => OpenCopy();

    private void OpenCopy()
    {
        if (CurrentFile is not { } file || Selected is not [var v]) return;
        _ = Try(async () =>
        {
            var path = _restore.MakeTempCopy(file, v);
            await MathcadLauncher.OpenAsync(path, _settings);
            return $"Opened a copy: {path}";
        });
    }

    private void OnViewOrCompare(object sender, RoutedEventArgs e)
    {
        if (Selected.Count == 2) OnCompareInBrowser(sender, e); else OnView(sender, e);
    }

    private void OnView(object sender, RoutedEventArgs e)
    {
        if (CurrentFile is not { } file || Selected is not [var v] || !WebReader.CanShow(v.FileName)) return;
        Do(() =>
        {
            Shell.Open(_restore.MakeTempPage(file, v, $"{v.FileName} · {VersionText.Name(v)}"));
            return "Opened in your browser.";
        });
    }

    private void OnCompareInBrowser(object sender, RoutedEventArgs e)
    {
        if (CurrentFile is not { } file || ToCompare(file) is not var (older, newer)) return;
        Do(() =>
        {
            Shell.Open(_restore.MakeTempComparison(file, older, newer, VersionText.Name));
            return "Opened in your browser.";
        });
    }

    private async void OnViewFile(object sender, RoutedEventArgs e) => await Try(async () =>
    {
        if (await PickWorksheet("Choose a worksheet to view") is not { } path) return null;
        Shell.Open(_restore.MakeTempPage(path));
        return $"Opened {Path.GetFileName(path)} in your browser.";
    });

    private async void OnCompareFiles(object sender, RoutedEventArgs e) => await Try(async () =>
    {
        if (await PickWorksheet("Choose the older worksheet") is not { } older) return null;
        if (await PickWorksheet($"Choose the worksheet to compare with {Path.GetFileName(older)}") is not { } newer) return null;
        Shell.Open(await Task.Run(() => _restore.MakeTempComparison(older, newer)));
        return "Opened in your browser.";
    });

    private async Task<string?> PickWorksheet(string title)
    {
        var picker = new FileOpenPicker(_window) { Title = title };
        foreach (var type in new[] { ".xmcd", ".xmcdz" }) picker.FileTypeFilter.Add(type);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private void OnAddSample(object sender, RoutedEventArgs e) => Do(() =>
    {
        var file = SampleHistory.Add(_store, new WorksheetValidator(null), DateTimeOffset.Now);
        OnlyMarked.IsChecked = false;
        Reload(file);
        return null;
    });

    private TrackedFile? Sample => _allSheets.Find(s => SampleHistory.IsSample(s.File))?.File;

    private void OnFilesMenuOpening(object? sender, object e)
    {
        MenuAddSample.Visibility = Sample is null ? Visibility.Visible : Visibility.Collapsed;
        MenuRemoveSample.Visibility = Sample is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnRemoveSample(object sender, RoutedEventArgs e) => Do(() =>
    {
        if (Sample is not { } sample) return null;
        _store.Forget(sample);
        Reload();
        return "The sample history was removed.";
    });

    private void OnWorksheetCompare(object sender, RoutedEventArgs e)
    {
        if (CurrentFile is not { } file || ToCompare(file) is not var (older, newer)) return;
        Do(() =>
        {
            Process.Start(new ProcessStartInfo(_settings.DiffToolPath)
            {
                ArgumentList = { _restore.MakeTempCopy(file, older), _restore.MakeTempCopy(file, newer) },
                WorkingDirectory = Path.GetDirectoryName(_settings.DiffToolPath)!,
                UseShellExecute = false,
            });
            return null;
        });
    }

    /// <summary>The two selected versions, or the selected one and the one before it; null (and says so) if there is none.</summary>
    private (VersionEntry Older, VersionEntry Newer)? ToCompare(TrackedFile file)
    {
        switch (Selected)
        {
            case [var newer, var older]: return (older, newer);
            case [var v] when VersionComparer.Previous(_store.ListVersions(file), v) is { } previous: return (previous, v);
            case [_]: Say(InfoBarSeverity.Informational, "This is the oldest version; there is nothing to compare it with."); return null;
            default: return null;
        }
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (CurrentFile is { } file && Selected is [var v]) Do(() => { Shell.Reveal(_store.VersionPath(file, v)); return null; });
    }

    private void OnSaveCopy(object sender, RoutedEventArgs e)
    {
        if (CurrentFile is { } file && Selected is [var v]) _ = SaveCopyAsync(file, v);
    }

    public Task SaveCopyAsync(TrackedFile file, VersionEntry version) => Try(async () =>
    {
        var extension = Path.GetExtension(version.FileName);
        var picker = new FileSavePicker(_window)
        {
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(version.FileName).Replace(':', ' ')} ({version.Time.LocalDateTime:yyyy-MM-dd HH.mm})",
            DefaultFileExtension = extension,
        };
        picker.FileTypeChoices.Add("Mathcad worksheet", [extension]);
        if (await picker.PickSaveFileAsync() is not { } picked) return null;
        _restore.SaveCopy(file, version, picked.Path);
        return $"Saved {picked.Path}";
    });

    private async void OnRestore(object sender, RoutedEventArgs e) => await Try(async () =>
    {
        if (CurrentFile is not { } file || Selected is not [var v]) return null;
        const string closeFirst = "Close it there first (don't save), then restore. Otherwise Mathcad would overwrite the restored file on its next save.";
        bool IsOpen() => _openPaths().Contains(file.SourcePath, StringComparer.OrdinalIgnoreCase);
        if (IsOpen())
        {
            await Ask($"{file.DisplayName} is open in Mathcad", Wrapped(closeFirst), null, "OK");
            return null;
        }
        var text = $"This replaces\n{file.SourcePath}\nwith the version from {v.Time.LocalDateTime:F}.\n\nThe current file is saved in history first, so you can undo this.";
        if (v.IsDamaged) text += $"\n\nWarning: this version failed its integrity check ({VersionText.Status(v.Status)}).";
        if (v.Kind == VersionKind.LiveExtract)
            text += "\n\nThis is a save-free snapshot: its equations are current as of that time, but text, plots and pictures come from an " +
                    "earlier version. Consider opening a copy first.";
        if (!await Ask("Restore this version?", Wrapped(text), "Restore", defaultButton: v.IsDamaged ? ContentDialogButton.Close : ContentDialogButton.Primary)) return null;
        if (IsOpen()) throw new InvalidOperationException($"{file.DisplayName} was opened in Mathcad meanwhile. {closeFirst}");
        _restore.RestoreToOriginal(file, v);
        Log.Info($"Restored {v.Id} to {file.SourcePath}");
        Reload(file);
        return $"Restored {file.DisplayName} to the version from {v.Time.LocalDateTime:g}.";
    });

    private async void OnLabel(object sender, RoutedEventArgs e) => await Try(async () =>
    {
        if (CurrentFile is not { } file || Selected is not [var v]) return null;
        var label = new TextBox { Text = v.Label ?? "", MaxLength = 200, PlaceholderText = "For example: Submitted HW3", Header = $"{VersionText.Kind(v.Kind)}, {v.Time.LocalDateTime:g}" };
        // A new label usually marks something worth keeping (a submission, a checkpoint), so pin it by default.
        var pin = new CheckBox { Content = "Pin: keep this version forever", IsChecked = v.Pinned || v.Label is null };
        label.Loaded += (_, _) => { label.Focus(FocusState.Programmatic); label.SelectAll(); };
        var panel = new StackPanel { Spacing = 12, MinWidth = 360, Children = { label, pin } };
        return await Ask("Label version", panel, "Save") ? Annotate(file, v, label.Text, pin.IsChecked == true) : null;
    });

    private void OnPin(object sender, RoutedEventArgs e)
    {
        if (CurrentFile is { } file && Selected is [var v]) Do(() => Annotate(file, v, v.Label, !v.Pinned));
    }

    private string Annotate(TrackedFile file, VersionEntry v, string? label, bool pinned)
    {
        var updated = _store.Annotate(file, v.Id, label, pinned)
                      ?? throw new InvalidOperationException("That version no longer exists (it may have been cleaned up).");
        Log.Info($"Annotated {file.SourcePath} {v.Id}: label={updated.Label ?? "(none)"}, pinned={updated.Pinned}");
        Reload(file);
        return updated.Label != v.Label ? updated.Label is null ? "Label removed." : $"Labeled \"{updated.Label}\"{(updated.Pinned ? " and pinned" : "")}."
            : updated.Pinned ? "Pinned: this version is kept forever." : "Not pinned: cleanup may remove this version if it is an automatic one.";
    }

    private async void OnExportToGit(object sender, RoutedEventArgs e) => await Try(async () =>
    {
        if (CurrentFile is { } file) await new GitExportDialog(_store, _settings, file, _window) { XamlRoot = XamlRoot, RequestedTheme = ActualTheme }.ShowAsync();
        return null;
    });

    private void OnPictureClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not byte[] file) return;
        Do(() =>
        {
            var path = Path.Combine(_restore.TempDir, $"picture-{Guid.NewGuid():N}.{(file is [0xFF, 0xD8, ..] ? "jpg" : "png")}");
            Directory.CreateDirectory(_restore.TempDir);
            File.WriteAllBytes(path, file);
            Shell.Open(path);
            return null;
        });
    }
}
