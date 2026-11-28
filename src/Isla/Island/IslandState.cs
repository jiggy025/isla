namespace Isla.Island;

/// <summary>
/// The island's states. Spec's "Peek" (brief grow for events) arrives in Stage 2.
/// </summary>
public enum IslandState
{
    /// <summary>Small pill showing the top-priority widget.</summary>
    Collapsed,

    /// <summary>Opened by a click; one widget at a time with page dots.</summary>
    Expanded,

    /// <summary>"Hide for now": only a thin bump at the top edge remains.</summary>
    Hidden,
}
