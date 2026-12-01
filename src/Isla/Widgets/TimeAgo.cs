namespace Isla.Widgets;

/// <summary>
/// "just now", "5m ago", "2h ago", "3d ago". A pure function of (when, now), so
/// the wording is unit-tested and shared by the Clipboard and Inbox rows.
/// Don't use it from a value converter: a converter only re-runs when its bound
/// value changes, so the label would never age. Store it in a view-model property
/// and refresh it on a timer instead (see ClipItemViewModel.AgeText).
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
