using Isla.Island;

namespace Isla.Tests;

public class IslandGesturesTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, -3)] // hand jitter
    [InlineData(-3, 2)]
    public void Small_move_is_a_click(double dx, double dy) =>
        Assert.Equal(GestureResult.Click, IslandGestures.Classify(IslandState.Collapsed, dx, dy, released: true));

    [Fact]
    public void Drag_up_only_hides_when_collapsed_or_peeking()
    {
        Assert.Equal(GestureResult.HideUp, IslandGestures.Classify(IslandState.Collapsed, 0, -14, released: false));
        Assert.Equal(GestureResult.HideUp, IslandGestures.Classify(IslandState.Peek, 3, -20, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Expanded, 0, -30, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Hidden, 0, -30, released: false));
    }

    [Fact]
    public void Drag_down_on_bump_reveals()
    {
        Assert.Equal(GestureResult.RevealDown, IslandGestures.Classify(IslandState.Hidden, 0, 8, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Collapsed, 0, 30, released: false));
    }

    [Fact]
    public void Small_drag_is_not_a_gesture_yet()
    {
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Hidden, 0, 6, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Collapsed, 0, -10, released: false));
        Assert.Equal(GestureResult.None, IslandGestures.Classify(IslandState.Collapsed, 10, 0, released: true)); // sideways drag
    }

    [Fact]
    public void Hide_again_after_delay_only_when_not_hovered()
    {
        Assert.True(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: false, TimeSpan.FromSeconds(5), seconds: 5));
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: true, TimeSpan.FromSeconds(9), seconds: 5));
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: false, TimeSpan.FromSeconds(4), seconds: 5));
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Expanded, mouseOver: false, TimeSpan.FromSeconds(9), seconds: 5));
    }

    [Fact]
    public void Hide_again_off_when_zero() =>
        Assert.False(HoverPolicy.ShouldHideAgain(IslandState.Collapsed, mouseOver: false, TimeSpan.FromHours(1), seconds: 0));

    [Theory]
    [InlineData(IslandState.Collapsed, 3, true)]
    [InlineData(IslandState.Collapsed, 1, true)]
    [InlineData(IslandState.Collapsed, 0, false)]
    [InlineData(IslandState.Expanded, 3, false)]
    [InlineData(IslandState.Peek, 3, false)]
    [InlineData(IslandState.Hidden, 3, false)]
    public void ShouldArmAutoHide_arms_on_collapsed_whenever_timeout_positive(
        IslandState state,
        int seconds,
        bool expected)
    {
        Assert.Equal(expected, HoverPolicy.ShouldArmAutoHide(state, seconds));
    }
}
