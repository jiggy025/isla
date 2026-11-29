using Isla.Island;

namespace Isla.Tests;

public class LiquidDragPhysicsTests
{
    [Fact]
    public void Notch_pull_within_click_slop_produces_zero_distortion()
    {
        var pull = LiquidDragPhysics.ComputeNotchPull(dxDip: 2, dyDip: 3);

        Assert.Equal(0, pull.Tension);
        Assert.Equal(0, pull.OffsetX);
        Assert.Equal(0, pull.OffsetY);
        Assert.Equal(1.0, pull.ScaleX);
        Assert.Equal(1.0, pull.ScaleY);
        Assert.False(pull.ShouldBreakAway);
    }

    [Fact]
    public void Notch_pull_stretches_monotonically_with_rubber_band_resistance_until_breakaway()
    {
        var gentle = LiquidDragPhysics.ComputeNotchPull(dxDip: 0, dyDip: 14);
        var strong = LiquidDragPhysics.ComputeNotchPull(dxDip: 0, dyDip: 32);
        var snap = LiquidDragPhysics.ComputeNotchPull(dxDip: 0, dyDip: 44);

        Assert.True(gentle.Tension > 0 && gentle.Tension < strong.Tension);
        Assert.True(gentle.OffsetY > 0 && gentle.OffsetY < strong.OffsetY);
        Assert.True(strong.OffsetY <= LiquidDragPhysics.MaxPullOffsetY);
        Assert.True(strong.ScaleY > 1.0 && strong.ScaleX < 1.0);
        Assert.False(strong.ShouldBreakAway);

        Assert.True(snap.ShouldBreakAway);
        Assert.Equal(1.0, snap.Tension);
    }

    [Fact]
    public void Liquid_bridge_pinches_narrower_as_tension_increases()
    {
        var early = LiquidDragPhysics.ComputeBridge(windowCenterX: 220, pillOffsetX: 0, pillOffsetY: 6, pillWidth: 200, pillHeight: 36, tension: 0.2);
        var late = LiquidDragPhysics.ComputeBridge(windowCenterX: 220, pillOffsetX: 0, pillOffsetY: 24, pillWidth: 200, pillHeight: 36, tension: 0.9);

        Assert.True(early.IsVisible);
        Assert.True(late.IsVisible);
        Assert.True(late.WaistHalfWidth < early.WaistHalfWidth);
        Assert.True(late.TopHalfWidth < early.TopHalfWidth);
        Assert.True(late.WaistHalfWidth >= 4.5);

        var none = LiquidDragPhysics.ComputeBridge(220, 0, 0.5, 200, 36, 0.0);
        Assert.False(none.IsVisible);
    }

    [Fact]
    public void Spring_glides_smoothly_to_target_and_settles_with_bounded_squash_and_skew()
    {
        var physics = new LiquidDragPhysics();
        physics.SnapTo(500, 100);

        var maxScaleDelta = 0.0;
        var maxSkewAbs = 0.0;

        // Simulate 1.2 seconds at 60 Hz moving toward (900, 300).
        for (var i = 0; i < 72; i++)
        {
            physics.Step(targetX: 900, targetY: 300, dpiScale: 1.0, dtSeconds: 1.0 / 60.0);
            maxScaleDelta = Math.Max(maxScaleDelta, Math.Max(Math.Abs(physics.ScaleX - 1.0), Math.Abs(physics.ScaleY - 1.0)));
            maxSkewAbs = Math.Max(maxSkewAbs, Math.Abs(physics.SkewX));
        }

        Assert.True(maxScaleDelta > 0.01 && maxScaleDelta <= 0.12, $"Unexpected scale delta {maxScaleDelta}");
        Assert.True(maxSkewAbs > 0.2 && maxSkewAbs <= 3.6, $"Unexpected skew {maxSkewAbs}");
        Assert.True(physics.IsSettled(900, 300));
        Assert.InRange(physics.PosX, 899.5, 900.5);
        Assert.InRange(physics.PosY, 299.5, 300.5);
    }

    [Fact]
    public void Breakaway_and_dock_impulses_wobble_then_settle_cleanly_even_with_large_dt()
    {
        var physics = new LiquidDragPhysics();
        physics.SnapTo(200, 200);
        physics.TriggerBreakawayBounce();

        physics.Step(200, 200, dpiScale: 1.0, dtSeconds: 0.25); // huge lag spike clamped safely
        Assert.True(double.IsFinite(physics.ScaleX) && double.IsFinite(physics.ScaleY));
        Assert.False(physics.IsSettled(200, 200));

        for (var i = 0; i < 90; i++)
        {
            physics.Step(200, 200, dpiScale: 1.0, dtSeconds: 1.0 / 60.0);
        }

        Assert.True(physics.IsSettled(200, 200));
        Assert.InRange(physics.ScaleX, 0.997, 1.003);
        Assert.InRange(physics.ScaleY, 0.997, 1.003);
    }
}
