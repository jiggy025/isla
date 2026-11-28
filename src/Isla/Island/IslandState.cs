namespace Isla.Island;

/// <summary>The island's states.</summary>
public enum IslandState
{
    /// <summary>Small pill showing the top-priority widget.</summary>
    Collapsed,

    /// <summary>Briefly grown on its own for an event (new song...), then back to Collapsed.</summary>
    Peek,

    /// <summary>Opened by a click; one widget at a time with page dots.</summary>
    Expanded,

    /// <summary>"Hide for now": only a thin bump at the top edge remains.</summary>
    Hidden,
}
