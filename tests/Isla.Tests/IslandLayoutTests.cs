using System.Windows;
using Isla.Island;

namespace Isla.Tests;

public class IslandLayoutTests
{
    [Fact]
    public void Notch_collapsed_is_attached_with_rounded_bottom()
    {
        var p = IslandLayout.Compute(IslandShape.Notch, IslandState.Collapsed);

        Assert.Equal((200d, 36d, 0d), (p.Width, p.Height, p.Top));
        Assert.Equal(new CornerRadius(0, 0, 18, 18), p.Radius);
    }

    [Fact]
    public void Notch_expanded_caps_radius_at_28()
    {
        var p = IslandLayout.Compute(IslandShape.Notch, IslandState.Expanded);

        Assert.Equal((400d, 200d, 0d), (p.Width, p.Height, p.Top));
        Assert.Equal(new CornerRadius(0, 0, 28, 28), p.Radius);
    }

    [Fact]
    public void Floating_expanded_has_gap_and_all_corners_rounded()
    {
        var p = IslandLayout.Compute(IslandShape.Floating, IslandState.Expanded);

        Assert.Equal((400d, 200d, 8d), (p.Width, p.Height, p.Top));
        Assert.Equal(new CornerRadius(28), p.Radius);
    }

    [Fact]
    public void Peek_is_340_by_64()
    {
        var p = IslandLayout.Compute(IslandShape.Notch, IslandState.Peek);

        Assert.Equal((340d, 64d, 0d), (p.Width, p.Height, p.Top));
        Assert.Equal(new CornerRadius(0, 0, 28, 28), p.Radius);
    }

    [Fact]
    public void Hidden_is_a_thin_bump()
    {
        var p = IslandLayout.Compute(IslandShape.Notch, IslandState.Hidden);

        Assert.Equal((80d, 6d), (p.Width, p.Height));
    }

    [Fact]
    public void Window_is_centered_on_monitor_top_edge() =>
        Assert.Equal(new Point(1920 + (1920 - 440) / 2.0, 0), IslandLayout.WindowPosition(new Rect(1920, 0, 1920, 1080)));
}
