using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace XmcdHistory;

internal static class Program
{
    // The same names as MathcadVCS uses: the two editions share their data, so only one of them may run at a time.
    private const string InstanceName = @"Local\MathcadVCS.SingleInstance";
    public const string ShowHistoryEventName = @"Local\MathcadVCS.ShowHistory";

    /// <summary>Passed by a copy that is restarting itself: wait for it to exit instead of deferring to it.</summary>
    public const string RestartArgument = "--restart";

    [STAThread]
    private static void Main(string[] args)
    {
        using var single = new Mutex(true, InstanceName, out var isFirst);
        if (!isFirst && args.Contains(RestartArgument)) isFirst = WaitForPreviousCopy(single);
        if (!isFirst)
        {
            // Already running: ask that copy to open its history window instead.
            if (EventWaitHandle.TryOpenExisting(ShowHistoryEventName, out var show)) { using (show) show.Set(); }
            else Native.Message("XmcdHistory or MathcadVCS is already running. Look for its icon in the system tray.", "XmcdHistory", Native.MB_ICONINFORMATION);
            return;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(start =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
    }

    private static bool WaitForPreviousCopy(Mutex single)
    {
        try { return single.WaitOne(TimeSpan.FromSeconds(20)); }
        catch (AbandonedMutexException) { return true; } // the old copy exited without releasing it: ours now
    }
}
