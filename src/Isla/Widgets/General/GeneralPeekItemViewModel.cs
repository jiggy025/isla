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
        bool isUrgent,
        bool isWorking = false,
        PermissionRequestViewModel? request = null,
        string? groupKey = null)
    {
        Request = request;
        GroupKey = groupKey ?? key;
        IsWorking = isWorking;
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

    /// <summary>Set on a permission-request row: what Claude wants to run, with Approve / Deny.</summary>
    public PermissionRequestViewModel? Request { get; }

    public bool IsPermissionRequest => Request is not null;

    /// <summary>
    /// A request row has no dismiss "X": dismissing must never silently drop a pending request
    /// (the user answers it with Approve / Deny).
    /// </summary>
    public bool CanDismiss => Request is null;

    /// <summary>Rows of one session share this, so a request row always sits next to its session row.</summary>
    public string GroupKey { get; }

    /// <summary>Within a group: request rows (0) come before the session's own row (1).</summary>
    public int GroupPart => Request is null ? 1 : 0;

    /// <summary>An AI session still working: listed so you can jump to it, but not counted in the badge.</summary>
    public bool IsWorking { get; }

    /// <summary>
    /// True when this row counts toward its tile's alert badge and sort timestamp:
    /// notifications, non-working sessions, and working sessions with an unanswered permission request
    /// (excluding individual request rows so each pending session counts once).
    /// </summary>
    internal bool CountsTowardBadge =>
        !IsPermissionRequest && (!IsWorking || ClaudeSession is { PendingPermissions.Count: > 0 });

    /// <summary>List order: needs you (0), working (1), then finished sessions and notifications (2).</summary>
    public int SortRank => IsUrgent ? 0 : IsWorking ? 1 : 2;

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

    internal static GeneralPeekItemViewModel FromPermissionRequest(
        ClaudeSessionViewModel session,
        PermissionRequestViewModel request,
        int index)
    {
        var group = $"ai:{session.AgentKey}:{session.SessionId}";
        return new GeneralPeekItemViewModel(
            key: $"{group}:perm:{index:D4}",
            notificationId: null,
            claudeSession: session,
            // With Claude's description, it leads and the full command sits underneath
            // (never shortened: the view wraps it). Without one, the command is the title.
            title: request.Description ?? request.DisplayTitle,
            body: request.Description is null ? request.Cwd : request.Summary,
            timestamp: session.UpdatedAt,
            isUrgent: true,
            request: request,
            groupKey: group);
    }

    internal static GeneralPeekItemViewModel FromClaudeSession(ClaudeSessionViewModel session)
    {
        var isUrgent = session.Status == ClaudeSessionStatus.NeedsYou || session.PendingPermissions.Count > 0;
        var isWorking = !isUrgent && session.Status == ClaudeSessionStatus.Working;
        var statusLabel = isUrgent ? "Needs you" : isWorking ? "Working" : "Finished";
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
            isUrgent: isUrgent,
            isWorking: isWorking);
    }
}
