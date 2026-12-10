using System.Windows;

namespace Isla.Island;

/// <summary>
/// Routed events a widget view can raise to ask the island window for something, without
/// referencing the window. They bubble up the element tree and <see cref="IslandWindow"/> handles them.
/// </summary>
public static class IslandEvents
{
    /// <summary>Open the island from the current peek, exactly as clicking the peek does.</summary>
    public static readonly RoutedEvent OpenFromPeekEvent = EventManager.RegisterRoutedEvent(
        "OpenFromPeek", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(IslandEvents));
}
