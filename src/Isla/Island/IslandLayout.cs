using System.Windows;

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
}
