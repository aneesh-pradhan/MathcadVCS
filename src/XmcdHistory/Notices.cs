using MathcadVCS.App;
using MathcadVCS.Core;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace XmcdHistory;

/// <summary>A notification. Clicking it, not one of its buttons, does <paramref name="Click"/>.</summary>
internal sealed record Notice(string Title, string Text, NoticeIcon Icon, NoticeAction Click)
{
    public IReadOnlyList<(string Label, NoticeAction Action)> Buttons { get; init; } = [];
    /// <summary>A newer notice with the same tag about the same worksheet replaces this one.</summary>
    public string Tag { get; init; } = "";
    /// <summary>For news that is soon out of date; Windows otherwise keeps notifications for three days.</summary>
    public TimeSpan? KeepFor { get; init; }
}

/// <summary>
/// Windows notifications, which stay in the notification center and have buttons. Where they don't work, such as when the
/// app runs as administrator, the tray icon shows a plain one instead.
/// </summary>
internal sealed class Notices : IDisposable
{
    private readonly TrayIcon _tray;
    private readonly Action<NoticeAction> _clicked;
    private readonly bool _registered;

    /// <param name="clicked">Called on any thread, also for a click that started the app.</param>
    public Notices(TrayIcon tray, Action<NoticeAction> clicked)
    {
        (_tray, _clicked) = (tray, clicked);
        try
        {
            if (!AppNotificationManager.IsSupported()) { Log.Warn("Windows notifications are not supported here; using tray notices"); return; }
            AppNotificationManager.Default.NotificationInvoked += OnInvoked; // before registering, or a click starts another process
            AppNotificationManager.Default.Register();
            _registered = true;
            // A click that started the app comes with the launch, not as an event.
            if (AppInstance.GetCurrent().GetActivatedEventArgs() is { Kind: ExtendedActivationKind.AppNotification, Data: AppNotificationActivatedEventArgs click })
                OnInvoked(AppNotificationManager.Default, click);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("Registering for notifications failed; using tray notices", ex); }
    }

    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs e)
    {
        try { _clicked(NoticeAction.From(e.Arguments)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("Notification click failed", ex); } // must not cross into Windows
    }

    public void Show(Notice notice)
    {
        if (!_registered || !TryShow(notice)) _tray.Notify(notice.Title, notice.Text, notice.Icon, () => _clicked(notice.Click));
    }

    private static bool TryShow(Notice notice)
    {
        try
        {
            var builder = new AppNotificationBuilder().AddText(notice.Title).AddText(notice.Text);
            foreach (var (key, value) in notice.Click.Arguments) builder.AddArgument(key, value);
            foreach (var (label, action) in notice.Buttons)
            {
                var button = new AppNotificationButton(label);
                foreach (var (key, value) in action.Arguments) button.AddArgument(key, value);
                builder.AddButton(button);
            }
            if (notice.Icon == NoticeIcon.Error) builder.SetDuration(AppNotificationDuration.Long);
            var notification = builder.BuildNotification();
            if (notice.Tag.Length > 0) (notification.Tag, notification.Group) = (notice.Tag, Group(notice.Click.File));
            if (notice.KeepFor is { } time) notification.Expiration = DateTimeOffset.Now + time;
            AppNotificationManager.Default.Show(notification);
            return notification.Id != 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Showing a notification failed; using a tray notice", ex);
            return false;
        }
    }

    /// <summary>The end of the key, which tells worksheets apart: Windows allows 64 characters.</summary>
    private static string Group(string? file) => file is null ? "app" : file.Length <= 64 ? file : file[^64..];

    /// <summary>From here on, clicking a notification starts the app again.</summary>
    public void Dispose()
    {
        if (!_registered) return;
        try { AppNotificationManager.Default.Unregister(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("Unregistering from notifications failed", ex); }
    }
}
