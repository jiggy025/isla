namespace Isla.Widgets;

/// <summary>
/// Optional extra contract for widgets that accept things dragged onto the island.
/// The island checks "is this widget an IFileDropTarget?" instead of knowing
/// about the Launcher specifically (interface segregation: only widgets that
/// care about drops implement it).
/// </summary>
public interface IFileDropTarget
{
    /// <summary>Higher priority wins when dropping onto the collapsed island regardless of widget order.</summary>
    int DropPriority => 0;

    /// <summary>Returns true when this widget can accept at least one of the dragged paths/links.</summary>
    bool CanAccept(IReadOnlyList<string> paths) => paths.Count > 0;

    /// <summary>Adds file/folder paths or http(s) links. Returns how many were actually added.</summary>
    int AddPaths(IReadOnlyList<string> paths);
}
