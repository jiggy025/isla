namespace Isla.Widgets;

/// <summary>
/// Optional contract for widgets that want the island to "peek": grow briefly
/// on its own (new song, timer done, ...), then shrink back. The island
/// subscribes to every widget that implements this.
/// </summary>
public interface IPeekSource
{
    event EventHandler? PeekRequested;
}
