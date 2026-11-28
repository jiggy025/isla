using System.Windows.Media;

namespace Isla.Widgets.General;

public enum NotificationSourceKind
{
    AiHooks,
    Notifications,
    RunningApp,
}

/// <summary>One deduplicated app entry offered in General Space's inline "+" picker.</summary>
public sealed record NotificationAppCandidate(
    string CanonicalKey,
    string DisplayName,
    string? AppUserModelId,
    string? ExecutablePath,
    ImageSource? Icon,
    bool SupportsLiveHooks,
    NotificationSourceKind SourceKind,
    string? IconPath = null)
{
    public bool HasIcon => Icon is not null;

    public string SourceTag => SupportsLiveHooks
        ? "AI hooks"
        : SourceKind == NotificationSourceKind.Notifications
            ? "Notifications"
            : "Running app";
}
