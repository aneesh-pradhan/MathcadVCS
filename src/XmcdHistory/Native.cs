using System.Runtime.InteropServices;

namespace XmcdHistory;

/// <summary>Message boxes for what must not be missed: they come to the front even when the app has no window.</summary>
internal static class Native
{
    public const uint MB_YESNO = 0x4, MB_ICONERROR = 0x10, MB_ICONWARNING = 0x30, MB_ICONINFORMATION = 0x40;
    private const uint MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
    private const int IDYES = 6;

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint owner, string text, string caption, uint type);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint window);

    public static bool Message(string text, string caption, uint type) =>
        MessageBox(0, text, caption, type | MB_SETFOREGROUND | MB_TOPMOST) == IDYES;

    /// <summary>Asks on a thread of its own, so the windows stay responsive meanwhile.</summary>
    /// <returns>True for Yes.</returns>
    public static Task<bool> AskAsync(string text, string caption) =>
        Task.Run(() => Message(text, caption, MB_YESNO | MB_ICONWARNING));
}
