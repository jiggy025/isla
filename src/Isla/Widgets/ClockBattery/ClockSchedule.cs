namespace Isla.Widgets.ClockBattery;

/// <summary>When the clock's next refresh should happen.</summary>
public static class ClockSchedule
{
    /// <summary>
    /// Time until the next whole minute. Recomputed on every tick, so a tick
    /// that arrives a little late doesn't push all later ticks late too (drift).
    /// </summary>
    public static TimeSpan DelayToNextMinute(DateTime now)
    {
        var intoMinute = TimeSpan.FromSeconds(now.Second) + TimeSpan.FromMilliseconds(now.Millisecond);
        return TimeSpan.FromMinutes(1) - intoMinute;
    }
}
