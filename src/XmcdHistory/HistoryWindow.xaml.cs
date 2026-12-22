using MathcadVCS.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace XmcdHistory;

/// <summary>The window around <see cref="HistoryPage"/>.</summary>
public sealed partial class HistoryWindow : Window
{
    private const int DefaultWidth = 1180, DefaultHeight = 760, MinWidth = 900, MinHeight = 520;
    private readonly HistoryPage _page;

    public HistoryWindow(HistoryStore store, RestoreService restore, AppSettings settings, Func<IReadOnlyList<string>> openPaths)
    {
        InitializeComponent();
        _page = new HistoryPage(store, restore, settings, openPaths, AppWindow.Id);
        Grid.SetRow(_page, 1);
        Root.Children.Add(_page);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));

        var scale = Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var (w, h) = (Math.Min((int)(DefaultWidth * scale), area.Width), Math.Min((int)(DefaultHeight * scale), area.Height));
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p)
            (p.PreferredMinimumWidth, p.PreferredMinimumHeight) = ((int)(MinWidth * scale), (int)(MinHeight * scale));
    }

    public void Show(TrackedFile? select)
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        Native.SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        _page.Reload(select);
    }

    public void OnVersionStored() => _page.OnVersionStored();

    public void ShowServiceStatus(string status) => _page.ShowServiceStatus(status);

    public Task SaveCopyAsync(TrackedFile file, VersionEntry version) => _page.SaveCopyAsync(file, version);
}
