using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace XmcdHistory;

internal static class Program
{
    // The same names as MathcadVCS uses: the two editions share their data, so only one of them may run at a time.
    private const string InstanceName = @"Local\MathcadVCS.SingleInstance";
    public const string ShowHistoryEventName = @"Local\MathcadVCS.ShowHistory";

    [STAThread]
    private static void Main()
    {
        using var single = new Mutex(true, InstanceName, out var isFirst);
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
}
