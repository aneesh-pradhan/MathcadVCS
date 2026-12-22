using MathcadVCS.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XmcdHistory;

/// <summary>The window around <see cref="HistoryPage"/>.</summary>
public sealed partial class HistoryWindow : Window
{
    private readonly HistoryPage _page;

    public HistoryWindow(HistoryStore store, RestoreService restore, AppSettings settings, Func<IReadOnlyList<string>> openPaths, Action showSettings)
    {
        InitializeComponent();
        _page = new HistoryPage(store, restore, settings, openPaths, showSettings, AppWindow.Id);
        Grid.SetRow(_page, 1);
        Root.Children.Add(_page);

        WindowFrame.Apply(this, AppTitleBar, new(1180, 760), new(900, 520));
    }

    public void Show(TrackedFile? select)
    {
        WindowFrame.BringToFront(this);
        _page.Reload(select);
    }

    public void OnVersionStored() => _page.OnVersionStored();

    public void OnSettingsChanged() => _page.OnSettingsChanged();

    public void ShowServiceStatus(string status) => _page.ShowServiceStatus(status);

    public Task SaveCopyAsync(TrackedFile file, VersionEntry version) => _page.SaveCopyAsync(file, version);
}
