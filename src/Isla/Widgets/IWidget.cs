using System.ComponentModel;

namespace Isla.Widgets;

/// <summary>
/// The contract every widget follows. The island doesn't know about clocks or
/// launchers; it only knows "things that implement IWidget". That's the
/// "program to an interface" idea, and it's what lets us add widgets in later
/// stages without touching the island code.
/// </summary>
public interface IWidget : INotifyPropertyChanged
{
    /// <summary>Stable id, e.g. "clock". Used later in settings for order/visibility.</summary>
    string Id { get; }

    /// <summary>Shown in the expanded header.</summary>
    string Title { get; }

    /// <summary>Higher wins the collapsed pill. See <see cref="WidgetPriority"/>.</summary>
    int Priority { get; }

    /// <summary>True when this widget has something worth showing in the collapsed pill.</summary>
    bool IsActive { get; }
}
