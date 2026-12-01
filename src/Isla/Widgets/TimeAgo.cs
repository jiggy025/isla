namespace Isla.Widgets;

/// <summary>
/// "just now", "5m ago", "2h ago", "3d ago". A pure function of (when, now), so
/// the wording is unit-tested and shared by the converter and view models.
/// </summary>
public static class TimeAgo
{
    public static string Format(DateTimeOffset when, DateTimeOffset now)
    {
        var ago = now - when;
        return ago.TotalMinutes < 1 ? "just now" // also covers small clock skew (negative)
            : ago.TotalHours < 1 ? $"{(int)ago.TotalMinutes}m ago"
            : ago.TotalDays < 1 ? $"{(int)ago.TotalHours}h ago"
            : $"{(int)ago.TotalDays}d ago";
    }
}
