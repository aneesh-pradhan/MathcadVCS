using System.Runtime.InteropServices;

namespace MathcadVCS.App.Com;

internal static class ComNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Tick; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>How long ago the user last touched the keyboard or mouse, in any program.</summary>
    public static TimeSpan SinceLastInput()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Tick)) : TimeSpan.Zero;
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void CLSIDFromProgID(string progId, out Guid clsid);

    [DllImport("oleaut32.dll", PreserveSig = false)]
    private static extern void GetActiveObject(ref Guid rclsid, IntPtr reserved,
        [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter? newFilter, out IOleMessageFilter? oldFilter);

    private const int MK_E_UNAVAILABLE = unchecked((int)0x800401E3);

    /// <summary>Marshal.GetActiveObject was removed in .NET Core; this is the same call.</summary>
    public static object? TryGetActiveObject(string progId)
    {
        try
        {
            CLSIDFromProgID(progId, out var clsid);
            GetActiveObject(ref clsid, IntPtr.Zero, out var obj);
            return obj;
        }
        catch (COMException ex) when (ex.HResult == MK_E_UNAVAILABLE)
        {
            return null; // not running
        }
    }

    /// <summary>
    /// Installs a message filter on the current STA thread so calls into a busy Mathcad
    /// (modal dialog open, long calculation) are retried briefly and then abandoned instead of hanging.
    /// </summary>
    public static void RegisterBusyFilter(TimeSpan giveUpAfter) =>
        CoRegisterMessageFilter(new BusyMessageFilter(giveUpAfter), out _);

    [ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleMessageFilter
    {
        [PreserveSig] int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);
        [PreserveSig] int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);
        [PreserveSig] int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
    }

    private sealed class BusyMessageFilter(TimeSpan giveUpAfter) : IOleMessageFilter
    {
        private const int SERVERCALL_RETRYLATER = 2;
        private const int PENDINGMSG_WAITDEFPROCESS = 2;

        public int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo) => 0;

        public int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType)
        {
            // Retry every 250 ms while the server says "busy", up to the limit; -1 cancels the call (throws RPC_E_CALL_REJECTED).
            if (dwRejectType == SERVERCALL_RETRYLATER && dwTickCount < giveUpAfter.TotalMilliseconds) return 250;
            return -1;
        }

        public int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType) => PENDINGMSG_WAITDEFPROCESS;
    }
}
