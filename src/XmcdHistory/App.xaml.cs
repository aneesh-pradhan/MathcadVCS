using MathcadVCS.App;
using MathcadVCS.Core;
using Microsoft.UI.Xaml;

namespace XmcdHistory;

public partial class App : Application
{
    private TrayController? _tray;

    public App()
    {
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown; // lives in the tray, usually without a window
        UnhandledException += (_, e) =>
        {
            Log.Error("UI exception", e.Exception);
            e.Handled = true; // keep taking snapshots
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception", e.ExceptionObject as Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var migration = AppSettings.MigrateData(); // first: it decides which folder the log and everything else is in
        Log.Info("XmcdHistory starting");
        if (migration is { Succeeded: true }) Log.Info($"Copied {migration.Files} files from {migration.From} to {migration.To}");
        else if (migration is not null) Log.Warn($"Could not move the data to {migration.To}, still using {migration.From}: {migration.Error}");
        try { _tray = new TrayController(migration); }
        catch (Exception ex)
        {
            Log.Error("Starting failed", ex);
            Native.Message($"XmcdHistory could not start: {ex.Message}", "XmcdHistory", Native.MB_ICONERROR);
            Exit();
        }
    }
}
