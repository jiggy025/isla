namespace Isla.Widgets.NowPlaying;

/// <summary>One media app as the chooser sees it: its id and whether it's playing.</summary>
public readonly record struct MediaSessionState(string AppId, bool IsPlaying);

/// <summary>
/// Decides which media app Now Playing shows when several have media. Pure logic with no
/// Windows types ("functional core"), so every rule is unit-tested; WindowsMediaSource only
/// feeds it and follows its answer. Stateful: it remembers who was playing last time, to
/// spot an app that has just *started* playing.
/// </summary>
public sealed class MediaSessionChooser
{
    private readonly Dictionary<string, bool> wasPlaying = new(StringComparer.Ordinal);

    /// <summary>The app the user picked in the switcher, or null for automatic choice.</summary>
    public string? PinnedId { get; private set; }

    /// <summary>The user picked this app: show it until it closes or another app starts playing.</summary>
    public void Pin(string appId) => PinnedId = appId;

    /// <summary>
    /// Several sessions can share one app id (Edge reports one per tab). Picks one per app:
    /// Windows' current session, else one that's playing, else the first. Returns their
    /// indexes in order of each app's first appearance.
    /// </summary>
    public static IReadOnlyList<int> PickPerApp(IReadOnlyList<(string AppId, bool IsPlaying, bool IsWindowsCurrent)> sessions)
    {
        var picks = new List<int>();
        var pickFor = new Dictionary<string, int>(StringComparer.Ordinal); // app id -> position in picks
        for (var i = 0; i < sessions.Count; i++)
        {
            var (appId, isPlaying, isCurrent) = sessions[i];
            if (!pickFor.TryGetValue(appId, out var slot))
            {
                pickFor[appId] = picks.Count;
                picks.Add(i);
                continue;
            }

            var held = sessions[picks[slot]];
            var better = !held.IsWindowsCurrent && (isCurrent || (isPlaying && !held.IsPlaying));
            if (better)
            {
                picks[slot] = i;
            }
        }

        return picks;
    }

    /// <param name="sessions">Every app with media, in Windows' order.</param>
    /// <param name="windowsCurrentId">The app Windows itself marks as current, if any.</param>
    /// <returns>The app id to show, or null when there are no sessions.</returns>
    public string? Choose(IReadOnlyList<MediaSessionState> sessions, string? windowsCurrentId)
    {
        if (PinnedId is { } pinned)
        {
            var pinnedGone = !sessions.Any(s => s.AppId == pinned);
            // A different app going paused -> playing (or appearing already playing) is a fresh
            // "play" by the user: their old pick no longer applies.
            var otherStarted = sessions.Any(s =>
                s.AppId != pinned && s.IsPlaying && !wasPlaying.GetValueOrDefault(s.AppId));
            if (pinnedGone || otherStarted)
            {
                PinnedId = null;
            }
        }

        wasPlaying.Clear();
        foreach (var s in sessions)
        {
            wasPlaying[s.AppId] = s.IsPlaying;
        }

        if (PinnedId is not null)
        {
            return PinnedId;
        }

        // Windows' pick if it's playing → the first app playing → Windows' pick (paused) → the first app.
        var current = sessions.FirstOrDefault(s => s.AppId == windowsCurrentId);
        if (current.AppId is not null && current.IsPlaying)
        {
            return current.AppId;
        }

        var firstPlaying = sessions.FirstOrDefault(s => s.IsPlaying);
        if (firstPlaying.AppId is not null)
        {
            return firstPlaying.AppId;
        }

        return current.AppId ?? (sessions.Count > 0 ? sessions[0].AppId : null);
    }
}
