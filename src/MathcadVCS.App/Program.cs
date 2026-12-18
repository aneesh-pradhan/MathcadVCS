using MathcadVCS.App.UI;

namespace MathcadVCS.App;

internal static class Program
{
    /// <summary>Signalled by a second launch to make the running copy show its history window.</summary>
    public const string ShowHistoryEventName = @"Local\MathcadVCS.ShowHistory";

    /// <summary>Passed by a copy that is restarting itself: wait for it to exit instead of deferring to it.</summary>
    public const string RestartArgument = "--restart";

    [STAThread]
    private static void Main(string[] args)
    {
        using var single = new Mutex(true, @"Local\MathcadVCS.SingleInstance", out var isFirst);
        if (!isFirst && args.Contains(RestartArgument)) isFirst = WaitForPreviousCopy(single);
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

    private static bool WaitForPreviousCopy(Mutex single)
    {
        try { return single.WaitOne(TimeSpan.FromSeconds(20)); }
        catch (AbandonedMutexException) { return true; } // the old copy exited without releasing it: ours now
    }
}
