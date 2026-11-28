namespace Isla.Widgets.Launcher;

/// <summary>
/// Placeholder for the "+" tile at the end of the launcher grid. The grid shows
/// entries followed by this marker; WPF picks a different DataTemplate for it
/// by its type. A single shared instance is enough (singleton).
/// </summary>
public sealed class AddTile
{
    public static AddTile Instance { get; } = new();

    private AddTile()
    {
    }
}
