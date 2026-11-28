namespace Isla.Widgets.General;

/// <summary>
/// Tracks open desktop application windows ordered by most recent foreground focus.
/// </summary>
public interface IRecentAppsTracker
{
    IReadOnlyList<RecentAppInfo> Current { get; }

    event EventHandler? Changed;

    void PruneClosedWindows();

    IntPtr? FindBestClaudeHostWindow(string? projectName);
}
