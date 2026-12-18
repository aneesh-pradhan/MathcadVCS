using MathcadVCS.App.UI;

namespace MathcadVCS.App;

internal static class Program
{
    /// <summary>Signalled by a second launch to make the running copy show its history window.</summary>
    public const string ShowHistoryEventName = @"Local\MathcadVCS.ShowHistory";

    [STAThread]
    private static void Main()
    {
        using var single = new Mutex(true, @"Local\MathcadVCS.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            // Already running: ask that copy to open its history window instead.
            if (EventWaitHandle.TryOpenExisting(ShowHistoryEventName, out var show)) { using (show) show.Set(); }
            else MessageBox.Show("MathcadVCS is already running. Look for its icon in the system tray.", "MathcadVCS",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log.Error("UI exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception", e.ExceptionObject as Exception);
        Log.Info("MathcadVCS starting");
        Application.Run(new TrayApp());
    }
}
