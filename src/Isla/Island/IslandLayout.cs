using System.Windows;
using Isla.Interop;

namespace Isla.Island;

/// <summary>Size, position from the window's top, and corner rounding of the pill.</summary>
public readonly record struct PillLayout(double Width, double Height, double Top, CornerRadius Radius);

/// <summary>
/// All the island's geometry as pure math (no WPF window needed), so it's unit-tested.
/// The window itself is a fixed 440x240 transparent box; only the pill inside it
/// changes size. Transparent pixels let clicks through to whatever is behind.
/// Sizes are WPF DIPs and are meant to be tuned by eye.
/// </summary>
public static class IslandLayout
{
    public const double WindowWidth = 440;
    public const double WindowHeight = 240;
    public const double FloatingGap = 8;
    public const double EdgeMargin = 8;
    private const double MaxRadius = 28;

    public static PillLayout Compute(IslandShape shape, IslandState state)
    {
        var (width, height) = state switch
        {
            IslandState.Expanded => (400d, 200d),
            IslandState.Peek => (340d, 64d),
            IslandState.Hidden => (80d, 6d),
            _ => (200d, 36d),
        };

        var r = Math.Min(height / 2, MaxRadius);

        // The hidden bump always hugs the top edge, even in Floating shape.
        if (shape == IslandShape.Floating && state != IslandState.Hidden)
        {
            return new PillLayout(width, height, FloatingGap, new CornerRadius(r));
        }

        // Notch: square top corners (attached to the screen edge), round bottom ones.
        return new PillLayout(width, height, 0, new CornerRadius(0, 0, r, r));
    }

    /// <summary>Top-left of the window so it's centered on the monitor's top edge.</summary>
    public static Point WindowPosition(Rect monitorBoundsDip) =>
        new(monitorBoundsDip.X + (monitorBoundsDip.Width - WindowWidth) / 2, monitorBoundsDip.Y);

    /// <summary>
    /// Clamps a monitor-local floating anchor (pill horizontal center X, pill top Y)
    /// so the visible pill stays completely inside <paramref name="monitorBoundsDip"/>.
    /// </summary>
    public static Point ClampFloatingAnchor(
        Rect monitorBoundsDip,
        Point anchorDip,
        IslandState state = IslandState.Collapsed)
    {
        var pill = Compute(IslandShape.Floating, state == IslandState.Hidden ? IslandState.Collapsed : state);
        var margin = state is IslandState.Expanded or IslandState.Peek ? EdgeMargin : 0.0;

        var minCenterX = pill.Width / 2.0 + margin;
        var maxCenterX = Math.Max(minCenterX, monitorBoundsDip.Width - pill.Width / 2.0 - margin);
        var minTop = margin;
        var maxTop = Math.Max(minTop, monitorBoundsDip.Height - pill.Height - margin);

        return new Point(
            Math.Clamp(anchorDip.X, minCenterX, maxCenterX),
            Math.Clamp(anchorDip.Y, minTop, maxTop));
    }

    /// <summary>
    /// Computes the 440x240 window top-left in global DIPs for any shape, state, and
    /// optional monitor-local floating anchor (pill center X, pill top Y).
    /// </summary>
    public static Point WindowPosition(
        Rect monitorBoundsDip,
        IslandShape shape,
        IslandState state,
        Point? floatingAnchorDip)
    {
        if (shape == IslandShape.Notch || state == IslandState.Hidden)
        {
            return WindowPosition(monitorBoundsDip);
        }

        var pill = Compute(IslandShape.Floating, state);
        var desired = floatingAnchorDip ?? new Point(monitorBoundsDip.Width / 2.0, FloatingGap);
        var clamped = ClampFloatingAnchor(monitorBoundsDip, desired, state);

        var pillLocalX = clamped.X - pill.Width / 2.0;
        var pillLocalY = clamped.Y;
        var windowLocalX = pillLocalX - (WindowWidth - pill.Width) / 2.0;
        var windowLocalY = pillLocalY - pill.Top;

        return new Point(monitorBoundsDip.X + windowLocalX, monitorBoundsDip.Y + windowLocalY);
    }

    /// <summary>
    /// Computes exact physical screen pixel coordinates for <c>SetWindowPos</c>,
    /// staying accurate on mixed-DPI multi-monitor layouts and negative origins.
    /// </summary>
    public static (int X, int Y) WindowPositionPx(
        MonitorInfo monitor,
        IslandShape shape,
        IslandState state,
        Point? floatingAnchorDip)
    {
        var dip = WindowPosition(monitor.BoundsDip, shape, state, floatingAnchorDip);
        var localX = dip.X - monitor.BoundsDip.X;
        var localY = dip.Y - monitor.BoundsDip.Y;
        return (
            monitor.BoundsPx.X + (int)Math.Round(localX * monitor.DpiScale),
            monitor.BoundsPx.Y + (int)Math.Round(localY * monitor.DpiScale));
    }
}
