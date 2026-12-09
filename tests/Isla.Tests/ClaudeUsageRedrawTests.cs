using Isla.Widgets.AiLimits;

namespace Isla.Tests;

/// <summary>
/// Claude redraws /usage several times while "Refreshing…", and the hidden probe can stop
/// reading while the newest copy is only half drawn. The reset times must survive that.
/// Text below is from a real /usage capture (2026-12-09), ANSI codes stripped.
/// </summary>
public class ClaudeUsageRedrawTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 1, 0, 0, TimeSpan.Zero);

    private const string FullScreen =
        "Current session ██████████████████████▌ 45% used Resets 1:40pm (Asia/Manila) " +
        "Current week (all models) █████████████████▌ 35% used Resets Dec 15, 4am (Asia/Manila) " +
        "What's contributing to your usage?\n";

    [Fact]
    public void A_complete_screen_has_both_reset_times()
    {
        Assert.True(ClaudeUsageOutputParser.TryParse(FullScreen, "Pro", Now, out var snap));

        Assert.Equal(new DateTimeOffset(2026, 12, 9, 5, 40, 0, TimeSpan.Zero), snap!.FiveHour!.ResetsAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.Zero), snap.Weekly!.ResetsAt); // Dec 15, 4am Manila
    }

    [Fact]
    public void A_half_drawn_last_copy_keeps_its_numbers_and_the_earlier_reset_times()
    {
        // The newest redraw has fresher numbers but was cut off before its "Resets" text.
        var output = FullScreen + "Refreshing…\n" +
            "Current session ████████████████████████ 46% used Current week (all models) ██████████████████ 36% used";

        Assert.True(ClaudeUsageOutputParser.TryParse(output, "Pro", Now, out var snap));

        Assert.Equal(46, snap!.FiveHour!.UsedPercent);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 5, 40, 0, TimeSpan.Zero), snap.FiveHour.ResetsAt);
        Assert.Equal(36, snap.Weekly!.UsedPercent);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.Zero), snap.Weekly.ResetsAt);
    }
}
