namespace Isla.Widgets.ClockBattery;

/// <summary>
/// A snapshot of the battery. A "record" is a class whose equality is based on
/// its values, which is handy for small immutable data like this.
/// </summary>
/// <param name="HasBattery">False on desktops: all battery UI is hidden.</param>
/// <param name="Remaining">Null when Windows doesn't know yet.</param>
public sealed record BatteryStatus(bool HasBattery, int Percent, bool IsCharging, TimeSpan? Remaining);

public interface IBatteryProvider
{
    BatteryStatus GetStatus();

    /// <summary>Raised when percent, charging state or power source changes.</summary>
    event EventHandler? Changed;
}
