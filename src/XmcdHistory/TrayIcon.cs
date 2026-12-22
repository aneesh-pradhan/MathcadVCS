using System.ComponentModel;
using System.Runtime.InteropServices;

namespace XmcdHistory;

internal enum TrayState { Ok, Paused, Alert }

internal enum NoticeIcon { Info = 1, Warning = 2, Error = 3 }

/// <summary>An entry of the tray menu; one with an empty text is a separator.</summary>
internal sealed record TrayMenuItem(string Text, Action? Click = null)
{
    public bool Checked { get; init; }
    public bool Default { get; init; }
    public IReadOnlyList<TrayMenuItem>? Children { get; init; }
    public static readonly TrayMenuItem Separator = new("");
}

/// <summary>
/// The icon in the notification area with its menu and notices, straight on the Windows functions: the Windows App SDK has
/// nothing for it. Create and use it on the UI thread, whose message loop also serves the icon's hidden window.
/// </summary>
internal sealed partial class TrayIcon : IDisposable
{
    private const int WM_NULL = 0, WM_CONTEXTMENU = 0x7B, WM_APP = 0x8000, CallbackMessage = WM_APP + 1;
    private const int NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, NIN_BALLOONUSERCLICK = 0x405;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4, NOTIFYICON_VERSION_4 = 4;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const uint MF_GRAYED = 1, MF_CHECKED = 8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 2, TPM_RETURNCMD = 0x100, IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
    private const int SM_CXSMICON = 49, SM_CYSMICON = 50, SM_MENUDROPALIGNMENT = 40;

    private readonly Func<IReadOnlyList<TrayMenuItem>> _menu;
    private readonly Action _open;
    private readonly WndProc _proc; // kept alive: Windows holds only a pointer to it
    private readonly nint _window;
    private readonly uint _taskbarCreated;
    private readonly Dictionary<TrayState, nint> _icons;
    private TrayState _state;
    private string _tip;
    private Action? _noticeClick;

    /// <param name="menu">Called each time the menu opens.</param>
    /// <param name="open">The icon was clicked.</param>
    public TrayIcon(string tip, TrayState state, Func<IReadOnlyList<TrayMenuItem>> menu, Action open)
    {
        (_tip, _state, _menu, _open, _proc) = (tip, state, menu, open, OnMessage);
        var (w, h) = (GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON));
        _icons = new[] { (TrayState.Ok, "app"), (TrayState.Paused, "paused"), (TrayState.Alert, "alert") }.ToDictionary(i => i.Item1,
            i => LoadImageW(0, Path.Combine(AppContext.BaseDirectory, "Assets", i.Item2 + ".ico"), IMAGE_ICON, w, h, LR_LOADFROMFILE));

        var instance = GetModuleHandleW(null);
        var cls = new WNDCLASSEX { cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = instance, lpszClassName = "XmcdHistory.Tray" };
        if (RegisterClassExW(ref cls) == 0) throw new Win32Exception();
        // A hidden ordinary window: message-only windows don't hear that Explorer restarted.
        _window = CreateWindowExW(0, cls.lpszClassName, "XmcdHistory", 0, 0, 0, 0, 0, 0, 0, instance, 0);
        if (_window == 0) throw new Win32Exception();
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        Add();
    }

    public TrayState State
    {
        get => _state;
        set { if (_state != value) { _state = value; Update(); } }
    }

    public string Tip
    {
        get => _tip;
        set { if (_tip != value) { _tip = value; Update(); } }
    }

    /// <summary>Shows a plain notification without buttons; see <see cref="Notices"/> for the usual ones.</summary>
    public void Notify(string title, string text, NoticeIcon icon, Action? onClick = null)
    {
        _noticeClick = onClick;
        var data = Data(NIF_INFO | NIF_SHOWTIP);
        data.szInfoTitle = Clip(title, 63);
        data.szInfo = Clip(text, 255);
        data.dwInfoFlags = (uint)icon;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _window, uID = 1, uFlags = flags, uCallbackMessage = CallbackMessage,
        hIcon = _icons[_state], szTip = Clip(_tip, 127), szInfo = "", szInfoTitle = "",
    };

    private void Add()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIconW(NIM_ADD, ref data);
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    private void Update()
    {
        var data = Data(NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private nint OnMessage(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (message == CallbackMessage)
            {
                switch ((int)(lParam & 0xFFFF))
                {
                    case NIN_SELECT or NIN_KEYSELECT: _open(); break;
                    case WM_CONTEXTMENU: ShowMenu((short)(wParam & 0xFFFF), (short)(wParam >> 16 & 0xFFFF)); break;
                    case NIN_BALLOONUSERCLICK: (var click, _noticeClick) = (_noticeClick, null); click?.Invoke(); break;
                }
                return 0;
            }
            if (message == _taskbarCreated && _taskbarCreated != 0) Add(); // Explorer restarted and forgot the icon
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MathcadVCS.App.Log.Error("Tray action failed", ex); // must not cross into Windows
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        var actions = new List<Action?>();
        var menu = Build(_menu(), actions);
        try
        {
            Native.SetForegroundWindow(_window); // or the menu would stay open when something else is clicked
            var align = GetSystemMetrics(SM_MENUDROPALIGNMENT) != 0 ? 8u : 0u;
            var chosen = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | align, x, y, _window, 0);
            PostMessageW(_window, WM_NULL, 0, 0);
            if (chosen > 0) actions[chosen - 1]?.Invoke();
        }
        finally { DestroyMenu(menu); } // and its submenus
    }

    private static nint Build(IReadOnlyList<TrayMenuItem> items, List<Action?> actions)
    {
        var menu = CreatePopupMenu();
        foreach (var item in items)
        {
            if (item.Text.Length == 0) { AppendMenuW(menu, MF_SEPARATOR, 0, null); continue; }
            var text = item.Text.Replace("&", "&&");
            if (item.Children is { } children) { AppendMenuW(menu, MF_POPUP, Build(children, actions), text); continue; }
            actions.Add(item.Click);
            AppendMenuW(menu, (item.Click is null ? MF_GRAYED : 0) | (item.Checked ? MF_CHECKED : 0), actions.Count, text);
            if (item.Default) SetMenuDefaultItem(menu, (uint)actions.Count, 0);
        }
        return menu;
    }

    public void Dispose()
    {
        var data = Data(0);
        Shell_NotifyIconW(NIM_DELETE, ref data);
        DestroyWindow(_window);
        foreach (var icon in _icons.Values) DestroyIcon(icon);
    }

    private delegate nint WndProc(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize; public uint style; public nint lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize; public nint hWnd; public uint uID, uFlags, uCallbackMessage; public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags; public Guid guidItem; public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEX cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadImageW(nint instance, string name, uint type, int w, int h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nint id, string? text);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(nint menu, uint item, uint byPosition);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint area);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
