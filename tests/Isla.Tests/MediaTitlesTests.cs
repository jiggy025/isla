using Isla.Widgets.NowPlaying;

namespace Isla.Tests;

public class MediaTitlesTests
{
    [Theory]
    [InlineData("(1) Facebook", "Facebook")]
    [InlineData("(12+) Facebook", "Facebook")]
    [InlineData("Song (Live)", "Song (Live)")]
    [InlineData("(1)", "")]
    [InlineData("", "")]
    public void Clean_drops_a_leading_unread_counter(string title, string expected) =>
        Assert.Equal(expected, MediaTitles.Clean(title));
}
