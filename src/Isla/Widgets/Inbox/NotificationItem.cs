namespace Isla.Widgets.Inbox;

/// <summary>
/// Immutable snapshot of one Windows toast notification.
/// </summary>
public sealed record NotificationItem(
    uint Id,
    string AppName,
    string AppUserModelId,
    string Title,
    string Body,
    DateTimeOffset CreatedAt,
    byte[]? AppIconBytes);
