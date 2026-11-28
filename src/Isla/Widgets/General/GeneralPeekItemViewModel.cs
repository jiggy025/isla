using CommunityToolkit.Mvvm.ComponentModel;
using Isla.Widgets.Claude;
using Isla.Widgets.Inbox;

namespace Isla.Widgets.General;

/// <summary>
/// One unread alert row (Windows toast notification or Claude Code session) shown inside General Space's inline peek.
/// </summary>
public sealed class GeneralPeekItemViewModel : ObservableObject
{
    public GeneralPeekItemViewModel(
        string key,
        uint? notificationId,
        ClaudeSessionViewModel? claudeSession,
        string title,
        string body,
        DateTimeOffset timestamp,
        bool isUrgent)
    {
        Key = key;
        NotificationId = notificationId;
        ClaudeSession = claudeSession;
        Title = title;
        Body = body;
        Timestamp = timestamp;
        IsUrgent = isUrgent;
    }

    public string Key { get; }
    public uint? NotificationId { get; }
    public ClaudeSessionViewModel? ClaudeSession { get; }
    public string Title { get; }
    public string Body { get; }
    public DateTimeOffset Timestamp { get; }
    public bool IsUrgent { get; }
    public bool HasBody => !string.IsNullOrWhiteSpace(Body);

    internal static GeneralPeekItemViewModel FromNotification(NotificationItem item)
    {
        string title;
        string body;
        if (!string.IsNullOrWhiteSpace(item.Title))
        {
            title = item.Title.Trim();
            body = string.IsNullOrWhiteSpace(item.Body) ? string.Empty : item.Body.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(item.Body))
        {
            title = item.Body.Trim();
            body = string.Empty;
        }
        else
        {
            title = !string.IsNullOrWhiteSpace(item.AppName) ? item.AppName.Trim() : "Notification";
            body = string.Empty;
        }

        return new GeneralPeekItemViewModel(
            key: $"notif:{item.Id}",
            notificationId: item.Id,
            claudeSession: null,
            title: title,
            body: body,
            timestamp: item.CreatedAt,
            isUrgent: false);
    }

    internal static GeneralPeekItemViewModel FromClaudeSession(ClaudeSessionViewModel session)
    {
        var isUrgent = session.Status == ClaudeSessionStatus.NeedsYou;
        var statusLabel = isUrgent ? "Needs you" : "Finished";
        var title = $"{session.ProjectName} · {statusLabel}";
        var body = !isUrgent && string.Equals(session.Detail, "Finished", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : session.Detail;

        return new GeneralPeekItemViewModel(
            key: $"ai:{session.AgentKey}:{session.SessionId}",
            notificationId: null,
            claudeSession: session,
            title: title,
            body: body,
            timestamp: session.UpdatedAt,
            isUrgent: isUrgent);
    }
}
