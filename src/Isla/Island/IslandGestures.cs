namespace Isla.Island;

public enum GestureResult
{
    /// <summary>Not a gesture (yet): keep watching the mouse.</summary>
    None,

    /// <summary>Released without really moving: a normal click.</summary>
    Click,

    /// <summary>Pulled up into the top edge: hide.</summary>
    HideUp,

    /// <summary>Pulled the hidden bump down: bring it back.</summary>
    RevealDown,
}

/// <summary>
/// The drag rules as a pure function: the window just reports how far the mouse
/// moved since the button went down. Keeping the rules here (not in mouse event
/// code) is what lets them be unit-tested without a mouse.
/// </summary>
public static class IslandGestures
{
    public const double ClickSlop = 4;   // smaller moves than this are hand jitter
    public const double HideDistance = 14;
    public const double RevealDistance = 8;

    /// <param name="dx">Horizontal movement in DIPs since mouse down.</param>
    /// <param name="dy">Vertical movement in DIPs; negative = up.</param>
    /// <param name="released">True when the mouse button was just released.</param>
    public static GestureResult Classify(IslandState state, double dx, double dy, bool released)
    {
        if (dy <= -HideDistance && state is IslandState.Collapsed or IslandState.Peek)
        {
            return GestureResult.HideUp; // never while expanded: you might be dragging a slider
        }
        if (dy >= RevealDistance && state == IslandState.Hidden)
        {
            return GestureResult.RevealDown;
        }
        if (released && Math.Abs(dx) < ClickSlop && Math.Abs(dy) < ClickSlop)
        {
            return GestureResult.Click;
        }
        return GestureResult.None;
    }
}

/// <summary>When to tuck the island away again after it was brought back or became idle.</summary>
public static class HoverPolicy
{
    /// <summary>True when the idle auto-hide countdown should be armed (startup, collapse, restore, or slider change).</summary>
    public static bool ShouldArmAutoHide(IslandState state, int seconds) =>
        seconds > 0 && state == IslandState.Collapsed;

    /// <param name="seconds">The "auto-hide after" setting; 0 = off.</param>
    public static bool ShouldHideAgain(IslandState state, bool mouseOver, TimeSpan sinceRestore, int seconds) =>
        seconds > 0
        && state == IslandState.Collapsed // not while you have it open or a peek is showing
        && !mouseOver
        && sinceRestore >= TimeSpan.FromSeconds(seconds);
}
