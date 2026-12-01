using Isla.Widgets;

namespace Isla.Tests;

public class TimeAgoTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(59, "just now")]
    [InlineData(60, "1m ago")]
    [InlineData(5 * 60 + 30, "5m ago")]
    [InlineData(2 * 3600, "2h ago")]
    [InlineData(3 * 86400, "3d ago")]
    public void Formats_how_long_ago(int secondsAgo, string expected) =>
        Assert.Equal(expected, TimeAgo.Format(Now.AddSeconds(-secondsAgo), Now));

    [Fact]
    public void A_time_slightly_in_the_future_is_just_now() =>
        Assert.Equal("just now", TimeAgo.Format(Now.AddSeconds(5), Now)); // clock skew, never "-0m ago"
}
