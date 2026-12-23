using System.Runtime.InteropServices;
using MathcadVCS.App;
using Windows.ApplicationModel;

namespace XmcdHistory;

/// <summary>
/// Starting at sign-in. The Store version uses the startup task in its manifest: Windows keeps a packaged app's registry
/// changes to itself, so an entry under the Run key would do nothing. Outside a package that entry is used.
/// </summary>
internal static class SignInStart
{
    private const string TaskId = "XmcdHistoryStartup"; // as in Package.appxmanifest

    public static bool IsPackaged { get; } = HasPackage();

    public static bool IsOn => IsPackaged
        ? State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy
        : Startup.IsRegistered && !Startup.IsOffInWindows;

    /// <summary>True if it was switched off in Windows, where only the user can switch it back on.</summary>
    public static bool IsOffInWindows => IsPackaged
        ? State is StartupTaskState.DisabledByUser or StartupTaskState.DisabledByPolicy
        : Startup.IsOffInWindows;

    /// <summary>Another copy that starts at sign-in ("MathcadVCS"), or null if there is none.</summary>
    public static string? OtherCopy => IsPackaged && Startup.IsOffInWindows ? null : Startup.OtherCopy;

    public static void Set(bool on)
    {
        if (!IsPackaged) Startup.Register(on);
        else if (on) Wait(async () => await (await StartupTask.GetAsync(TaskId)).RequestEnableAsync());
        else Wait(async () => { (await StartupTask.GetAsync(TaskId)).Disable(); return true; });
    }

    private static StartupTaskState State => Wait(async () => (await StartupTask.GetAsync(TaskId)).State);

    /// <summary>Runs off the UI thread, which would otherwise wait for itself.</summary>
    private static T Wait<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();

    private static bool HasPackage()
    {
        const int noPackage = 15700; // APPMODEL_ERROR_NO_PACKAGE
        var length = 0;
        return GetCurrentPackageFullName(ref length, 0) != noPackage;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int length, nint name);
}
