using System.Windows;
using Isla.Interop;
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

    [Fact]
    public void Floating_with_null_anchor_matches_default_top_center()
    {
        var bounds = new Rect(0, 0, 1920, 1080);

        var pos = IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Collapsed, floatingAnchorDip: null);

        Assert.Equal(IslandLayout.WindowPosition(bounds), pos);
    }

    [Fact]
    public void Floating_custom_anchor_places_collapsed_pill_at_exact_center_and_top()
    {
        var bounds = new Rect(0, 0, 1920, 1080);
        var anchor = new Point(500, 300);

        var pos = IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Collapsed, anchor);

        Assert.Equal(new Point(500 - 220, 300 - 8), pos);
    }

    [Fact]
    public void Floating_expanded_near_edges_clamps_visible_card_inside_monitor()
    {
        var bounds = new Rect(0, 0, 1920, 1080);

        var pos = IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Expanded, new Point(1820, 1040));
        Assert.Equal(new Point(1492, 864), pos);

        var leftPos = IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Expanded, new Point(100, 4));
        Assert.Equal(new Point(-12, 0), leftPos);
    }

    [Fact]
    public void Hidden_and_notch_always_stay_top_center_even_with_floating_anchor()
    {
        var bounds = new Rect(0, 0, 1920, 1080);
        var anchor = new Point(400, 500);

        Assert.Equal(
            IslandLayout.WindowPosition(bounds),
            IslandLayout.WindowPosition(bounds, IslandShape.Floating, IslandState.Hidden, anchor));
        Assert.Equal(
            IslandLayout.WindowPosition(bounds),
            IslandLayout.WindowPosition(bounds, IslandShape.Notch, IslandState.Collapsed, anchor));
    }

    [Fact]
    public void ClampFloatingAnchor_keeps_out_of_bounds_coordinates_on_screen()
    {
        var bounds = new Rect(0, 0, 1280, 720);

        Assert.Equal(new Point(100, 0), IslandLayout.ClampFloatingAnchor(bounds, new Point(-50, -20)));
        Assert.Equal(new Point(1180, 684), IslandLayout.ClampFloatingAnchor(bounds, new Point(3000, 2000)));
        Assert.Equal(new Point(208, 8), IslandLayout.ClampFloatingAnchor(bounds, new Point(10, 0), IslandState.Expanded));
        Assert.Equal(new Point(1072, 512), IslandLayout.ClampFloatingAnchor(bounds, new Point(1270, 710), IslandState.Expanded));
    }

    [Fact]
    public void WindowPositionPx_scales_monitor_local_dips_accurately_for_mixed_dpi_and_negative_origin()
    {
        var monitor = new MonitorInfo(@"\\.\DISPLAY2", new Int32Rect(-1920, 0, 1920, 1080), false, 1.5);

        var (x, y) = IslandLayout.WindowPositionPx(monitor, IslandShape.Notch, IslandState.Collapsed, null);

        Assert.Equal((-1290, 0), (x, y));
    }
}
