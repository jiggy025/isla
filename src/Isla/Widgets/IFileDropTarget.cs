namespace Isla.Widgets;

/// <summary>
/// Optional extra contract for widgets that accept things dragged onto the island.
/// The island checks "is this widget an IFileDropTarget?" instead of knowing
/// about the Launcher specifically (interface segregation: only widgets that
/// care about drops implement it).
/// </summary>
public interface IFileDropTarget
{
    /// <summary>Adds file/folder paths or http(s) links. Returns how many were actually added.</summary>
    int AddPaths(IReadOnlyList<string> paths);
}
