using Microsoft.Win32;

namespace MathcadVCS.App;

/// <summary>
/// Starting at sign-in, through the user's Run key. MathcadVCS and XmcdHistory share one entry: only one of them can run
/// at a time, so turning this on in one takes over from the other. install.ps1 writes the same entry.
/// </summary>
internal static class Startup
{
    private const string Entry = "MathcadVCS";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    private static string? Registered
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Entry) as string;
        }
    }

    /// <summary>True if this copy of the app is registered to start, whether or not Windows lets it.</summary>
    public static bool IsRegistered => string.Equals(Registered, Command, StringComparison.OrdinalIgnoreCase);

    /// <summary>The program that starts instead of this copy ("MathcadVCS"), or null if there is none.</summary>
    public static string? OtherCopy =>
        Registered is { Length: > 0 } other && !IsRegistered ? Path.GetFileNameWithoutExtension(other.Trim().Trim('"')) : null;

    /// <summary>True if the user switched the entry off in Task Manager or Windows Settings, which leaves it registered.</summary>
    public static bool IsOffInWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return key?.GetValue(Entry) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
        }
    }

    /// <summary>Registers this copy, or removes its entry. Another copy's entry is replaced, but never removed.</summary>
    public static void Register(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(Entry, Command);
        else if (IsRegistered) key.DeleteValue(Entry, throwOnMissingValue: false);
    }
}
