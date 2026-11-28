using Isla.Widgets.ClockBattery;

namespace Isla.Tests;

// Review fix: recomputing the delay on every tick keeps the clock on the
// minute boundary instead of drifting by the timer's dispatch latency.
public class ClockScheduleTests
{
    [Fact]
    public void Delay_reaches_the_next_whole_minute() =>
        Assert.Equal(TimeSpan.FromMilliseconds(14_750),
            ClockSchedule.DelayToNextMinute(new DateTime(2026, 11, 28, 8, 30, 45, 250)));

    [Fact]
    public void Tick_arriving_slightly_late_aims_at_the_following_minute() =>
        Assert.Equal(TimeSpan.FromMilliseconds(59_880),
            ClockSchedule.DelayToNextMinute(new DateTime(2026, 11, 28, 8, 31, 0, 120)));

    [Fact]
    public void Delay_on_exact_minute_is_a_full_minute() =>
        Assert.Equal(TimeSpan.FromMinutes(1),
            ClockSchedule.DelayToNextMinute(new DateTime(2026, 11, 28, 8, 31, 0, 0)));
}
