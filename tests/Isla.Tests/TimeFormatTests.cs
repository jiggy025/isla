using Isla.Widgets.NowPlaying;

namespace Isla.Tests;

public class TimeFormatTests
{
    [Fact] public void Minutes_and_seconds() => Assert.Equal("1:05", TimeFormat.Format(TimeSpan.FromSeconds(65)));

    [Fact] public void Two_digit_minutes() => Assert.Equal("12:30", TimeFormat.Format(TimeSpan.FromSeconds(750)));

    [Fact] public void Hours_when_over_an_hour() => Assert.Equal("1:02:03", TimeFormat.Format(TimeSpan.FromSeconds(3723)));

    [Fact] public void Negative_is_zero() => Assert.Equal("0:00", TimeFormat.Format(TimeSpan.FromSeconds(-5)));
}
