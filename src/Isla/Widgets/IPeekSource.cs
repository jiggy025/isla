namespace Isla.Widgets;

/// <summary>
/// Optional contract for widgets that want the island to "peek": grow briefly
/// on its own (new song, timer done, ...), then shrink back. The island
/// subscribes to every widget that implements this.
/// </summary>
public interface IPeekSource
{
    event EventHandler? PeekRequested;

    /// <summary>
    /// True while this widget is showing an actionable prompt (such as a pending
    /// Claude permission request) that should stay open on the notch until the
    /// user answers or explicitly hides it.
    /// </summary>
    bool KeepPeekOpen => false;
}
