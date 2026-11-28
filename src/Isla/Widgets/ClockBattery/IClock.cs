namespace Isla.Widgets.ClockBattery;

/// <summary>Abstraction over "what time is it" so tests can freeze time.</summary>
public interface IClock
{
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.Now;
}
