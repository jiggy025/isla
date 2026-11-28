namespace Isla.Widgets.Inbox;

public enum NotificationAccessStatus
{
    Allowed,
    Denied,
    NeedsIdentity,
    Unavailable
}

/// <summary>
/// Live source of Windows toast notifications and actions (dismiss / open app).
/// </summary>
public interface INotificationSource
{
    NotificationAccessStatus AccessStatus { get; }
    IReadOnlyList<NotificationItem> Current { get; }

    event EventHandler? Changed;
    event EventHandler<NotificationItem>? Added;

    Task RequestAccessAsync();
    void Dismiss(uint id);
    void OpenApp(string appUserModelId);
}
