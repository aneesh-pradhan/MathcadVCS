using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace XmcdHistory;

/// <summary>What the app's windows have in common around their content.</summary>
internal static class WindowFrame
{
    /// <summary>Sets up the title bar and icon, and centers the window. Sizes are in effective pixels.</summary>
    public static void Apply(Window window, TitleBar titleBar, SizeInt32 size, SizeInt32 minimum)
    {
        var app = window.AppWindow;
        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(titleBar);
        app.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        app.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));

        var scale = Native.GetDpiForWindow(Handle(window)) / 96.0;
        var area = DisplayArea.GetFromWindowId(app.Id, DisplayAreaFallback.Nearest).WorkArea;
        var (w, h) = (Math.Min((int)(size.Width * scale), area.Width), Math.Min((int)(size.Height * scale), area.Height));
        app.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        if (app.Presenter is OverlappedPresenter p)
            (p.PreferredMinimumWidth, p.PreferredMinimumHeight) = ((int)(minimum.Width * scale), (int)(minimum.Height * scale));
    }

    public static void BringToFront(Window window)
    {
        if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        window.Activate();
        Native.SetForegroundWindow(Handle(window));
    }

    private static nint Handle(Window window) => WinRT.Interop.WindowNative.GetWindowHandle(window);
}
