using MathcadVCS.App;
using MathcadVCS.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;

namespace XmcdHistory;

/// <summary>Edits the settings. As in Windows Settings, each change is saved and applied at once.</summary>
public sealed partial class SettingsWindow : Window
{
    private readonly AppSettings _settings, _atStart;
    private readonly HistoryStore _store;
    private readonly Action _changed, _pruned, _restart;
    private bool _filling; // the controls are being set from the settings, not by the user
    private bool _asking;  // a dialog is open or about to be; a window can show only one

    /// <param name="settings">The settings the services use; changes go straight into them.</param>
    /// <param name="atStart">The settings the app started with, to tell which changes wait for a restart.</param>
    /// <param name="changed">Called after each change; expected to call <see cref="Fill"/>.</param>
    /// <param name="pruned">Called when versions over a lowered limit were removed.</param>
    public SettingsWindow(AppSettings settings, AppSettings atStart, HistoryStore store, Action changed, Action pruned, Action restart)
    {
        (_settings, _atStart, _store, _changed, _pruned, _restart) = (settings, atStart, store, changed, pruned, restart);
        _filling = true; // setting the limits below can already change the values
        InitializeComponent();
        WindowFrame.Apply(this, AppTitleBar, new(760, 800), new(560, 400));
        (Interval.Minimum, Interval.Maximum) = (AppSettings.MinAutoSnapshotSeconds, AppSettings.MaxAutoSnapshotSeconds);
        (Poll.Minimum, Poll.Maximum) = (AppSettings.MinPollSeconds, AppSettings.MaxPollSeconds);
        (MaxVersions.Minimum, MaxVersions.Maximum) = (AppSettings.MinVersionsPerFile, AppSettings.MaxVersionsPerFileLimit);
        AppWindow.Closing += (_, e) =>
        {
            // A number box takes over what was typed when it loses the focus, which closing alone doesn't do.
            if (Root.XamlRoot is null || FocusManager.GetFocusedElement(Root.XamlRoot) is not TextBox) return;
            e.Cancel = true;
            Automatic.Focus(FocusState.Programmatic);
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => { if (!_asking) Close(); });
        };
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) FillStartup(); }; // Windows Settings can change it
        Fill();
    }

    /// <summary>Shows the current settings, which the tray menu can also change.</summary>
    public void Fill()
    {
        var s = _settings;
        var defaults = s.Defaults();
        _filling = true;
        Automatic.IsOn = !s.AutoSnapshotPaused;
        Interval.Value = s.AutoSnapshotSeconds;
        IntervalCard.Description = "At most one snapshot per worksheet in this time, and only while it has unsaved changes." +
            (s.AutoSnapshotSeconds < 60 ? "" : $" Now {VersionText.Duration(s.AutoSnapshotSeconds)}.");
        Poll.Value = s.PollSeconds;
        Method.SelectedIndex = (int)s.SnapshotMethod;
        MethodCard.Description = s.SnapshotMethod switch
        {
            SnapshotMethod.SaveCopy => "Mathcad always saves a full copy, even while the worksheet has equation errors.",
            SnapshotMethod.SaveFree => "Reads the equations only and never asks Mathcad to save.",
            _ => "Mathcad saves a full copy, or only the equations are read while the worksheet has equation errors.",
        };
        Warn.IsOn = s.WarnOnEquationErrors;
        MaxVersions.Value = s.MaxVersionsPerFile;
        HistoryCard.Description = s.ResolvedHistoryDir;
        DefaultHistory.IsEnabled = s.HistoryDir.Length > 0;
        MathcadCard.Description = s.MathcadDir;
        DefaultMathcad.IsEnabled = s.MathcadDir != defaults.MathcadDir;
        AutosaveCard.Description = s.MathcadAutosaveDir.Length > 0
            ? $"New files here are copied into the history: {s.MathcadAutosaveDir}" : "Mathcad's autosaves are not copied into the history.";
        DefaultAutosave.IsEnabled = s.MathcadAutosaveDir != defaults.MathcadAutosaveDir;
        NoAutosave.IsEnabled = s.MathcadAutosaveDir.Length > 0;
        _filling = false;
        FillStartup();

        var warnings = s.Warnings();
        FolderWarning.Message = string.Join("\n", warnings);
        FolderWarning.IsOpen = warnings.Count > 0;

        var waiting = AppSettings.ChangesNeedingRestart(_atStart, s);
        RestartNeeded.Message = $"XmcdHistory has to restart to use the new {string.Join(" and ", waiting)}." +
            (waiting.Contains("history folder") ? $" Versions stored so far stay in {_atStart.ResolvedHistoryDir}." : "");
        RestartNeeded.IsOpen = waiting.Count > 0;
    }

    private void FillStartup()
    {
        var off = SignInStart.IsOffInWindows;
        _filling = true;
        StartWithWindows.IsOn = SignInStart.IsOn;
        _filling = false;
        StartupCard.Description = off ? "Turned off in Windows. You can only turn it back on in Windows Settings, under Apps > Startup."
            : SignInStart.OtherCopy is not { } other ? "Starts XmcdHistory in the system tray when you sign in."
            : SignInStart.IsPackaged ? $"{other} starts when you sign in, and only one of the two can run. To use XmcdHistory instead, also turn {other} off in Windows Settings, under Apps > Startup."
            : $"{other} starts when you sign in. Turn this on to start XmcdHistory instead.";
    }

    /// <summary>Saves and applies a change, or says why that's not possible and leaves the settings as they were.</summary>
    /// <returns>True if the change is in effect.</returns>
    private bool Set(string what, Action<AppSettings> change)
    {
        if (_filling) return false;
        var edited = _settings.Clone();
        change(edited);
        edited.Normalize();
        Message.IsOpen = false;
        try
        {
            if (edited.Problems() is { Count: > 0 } problems) throw new IOException(string.Join("\n", problems));
            edited.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail("The change could not be saved", ex);
            return false;
        }
        _settings.CopyFrom(edited);
        Log.Info($"Setting changed: {what}");
        _changed();
        return true;
    }

    private void Fail(string what, Exception ex)
    {
        Log.Error(what, ex);
        Say(InfoBarSeverity.Error, what, ex.Message);
        Fill();
    }

    private void Say(InfoBarSeverity severity, string title, string text) =>
        (Message.Severity, Message.Title, Message.Message, Message.IsOpen) = (severity, title, text, true);

    private void OnAutomatic(object sender, RoutedEventArgs e) =>
        Set($"automatic snapshots {(Automatic.IsOn ? "on" : "off")}", s => s.AutoSnapshotPaused = !Automatic.IsOn);

    private void OnWarn(object sender, RoutedEventArgs e) =>
        Set($"equation error warnings {(Warn.IsOn ? "on" : "off")}", s => s.WarnOnEquationErrors = Warn.IsOn);

    private void OnStartWithWindows(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        Message.IsOpen = false;
        try { Shell.StartWithWindows(StartWithWindows.IsOn); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Fail("Starting with Windows could not be changed", ex); }
        FillStartup();
    }

    private void OnMethod(object sender, SelectionChangedEventArgs e)
    {
        var method = (SnapshotMethod)Method.SelectedIndex;
        if (Method.SelectedIndex >= 0) Set($"snapshot method {method}", s => s.SnapshotMethod = method);
    }

    private void OnInterval(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (Entered(e) is { } n) Set($"auto-snapshot every {n} s", s => s.AutoSnapshotSeconds = n);
    }

    private void OnPoll(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (Entered(e) is { } n) Set($"poll every {n} s", s => s.PollSeconds = n);
    }

    private async void OnMaxVersions(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (Entered(e) is { } n) await SetWithLimit(n, () => Set($"keep {n} versions", s => s.MaxVersionsPerFile = n));
    }

    /// <summary>The whole number the user entered. Null if they didn't; an emptied box gets its value back.</summary>
    private int? Entered(NumberBoxValueChangedEventArgs e)
    {
        if (_filling) return null;
        if (!double.IsNaN(e.NewValue)) return (int)Math.Round(e.NewValue);
        Fill();
        return null;
    }

    /// <summary>Makes a change that includes the version limit, after asking what to do with versions over a lower one.</summary>
    private async Task SetWithLimit(int limit, Func<bool> set)
    {
        if (_asking) return;
        try
        {
            var over = limit < _settings.MaxVersionsPerFile ? await Task.Run(() => _store.CountPrunable(limit)) : 0;
            var snapshots = over == 1 ? "snapshot" : "snapshots";
            var answer = over == 0 ? ContentDialogResult.Secondary : await Ask($"Remove {over:N0} older {snapshots}?",
                $"With {limit:N0} versions per worksheet, {over:N0} automatic {snapshots} would be over the limit. Removed versions can't be recovered.\n\n" +
                "If you keep them for now, each worksheet is still trimmed the next time it gets a new version.", "Remove now", "Keep for now");
            if (answer == ContentDialogResult.None) { Fill(); return; }
            if (!set() || answer != ContentDialogResult.Primary) return;

            var removed = await Task.Run(_store.PruneAll);
            Log.Info($"Removed {removed} versions over the new limit of {limit}");
            _pruned();
            Say(InfoBarSeverity.Success, "", $"Removed {removed:N0} older {(removed == 1 ? "snapshot" : "snapshots")}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail("Applying the version limit failed", ex); }
    }

    private async void OnRestoreDefaults(object sender, RoutedEventArgs e)
    {
        if (_asking || await Ask("Restore the default settings?",
                "This resets everything in this window, including the folders, except whether XmcdHistory starts with Windows. No stored versions are moved.", "Restore defaults") != ContentDialogResult.Primary) return;
        var defaults = _settings.Defaults();
        await SetWithLimit(defaults.MaxVersionsPerFile, () => Set("defaults restored", s => s.CopyFrom(defaults)));
    }

    private async void OnBrowseHistory(object sender, RoutedEventArgs e)
    {
        if (await Pick("Choose where versions are stored", _settings.ResolvedHistoryDir) is { } dir) Set($"history folder '{dir}'", s => s.HistoryDir = dir);
    }

    private async void OnBrowseMathcad(object sender, RoutedEventArgs e)
    {
        if (await Pick("Choose the folder that contains mathcad.exe", _settings.MathcadDir) is { } dir) Set($"Mathcad folder '{dir}'", s => s.MathcadDir = dir);
    }

    private async void OnBrowseAutosave(object sender, RoutedEventArgs e)
    {
        if (await Pick("Choose Mathcad's autosave folder", _settings.MathcadAutosaveDir) is { } dir) Set($"autosave folder '{dir}'", s => s.MathcadAutosaveDir = dir);
    }

    private void OnDefaultHistory(object sender, RoutedEventArgs e) => Set("default history folder", s => s.HistoryDir = "");
    private void OnDefaultMathcad(object sender, RoutedEventArgs e) => Set("default Mathcad folder", s => s.MathcadDir = s.Defaults().MathcadDir);
    private void OnDefaultAutosave(object sender, RoutedEventArgs e) => Set("default autosave folder", s => s.MathcadAutosaveDir = s.Defaults().MathcadAutosaveDir);
    private void OnNoAutosave(object sender, RoutedEventArgs e) => Set("autosaves not copied", s => s.MathcadAutosaveDir = "");
    private void OnOpenHistory(object sender, RoutedEventArgs e) => Shell.OpenFolder(_settings.ResolvedHistoryDir);
    private void OnRestart(object sender, RoutedEventArgs e) => _restart();

    private async Task<string?> Pick(string title, string current)
    {
        try
        {
            var picker = new FolderPicker(AppWindow.Id) { Title = title };
            if (Directory.Exists(current)) picker.SuggestedStartFolder = current;
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail("The folder could not be chosen", ex);
            return null;
        }
    }

    /// <returns>None for Cancel, and if another dialog is open.</returns>
    private async Task<ContentDialogResult> Ask(string title, string text, string primary, string secondary = "")
    {
        if (_asking) return ContentDialogResult.None;
        _asking = true;
        try
        {
            return await new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = primary, SecondaryButtonText = secondary, CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close, RequestedTheme = Root.ActualTheme,
            }.ShowAsync();
        }
        finally { _asking = false; }
    }
}
