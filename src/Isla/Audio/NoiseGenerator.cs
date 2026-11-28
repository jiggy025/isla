namespace Isla.Audio;

/// <summary>
/// Produces noise one sample at a time, in [-1, 1].
/// <list type="bullet">
/// <item><b>White</b>: every sample random. Equal energy at all pitches: a hiss.</item>
/// <item><b>Pink</b>: white noise through a filter that softens high pitches (Paul
/// Kellet's well-known approximation). Sounds like steady rain.</item>
/// <item><b>Brown</b>: a "random walk": each sample = previous + a small random step.
/// Changes slowly, so it's deep, like a waterfall or distant thunder.</item>
/// </list>
/// A fixed <c>seed</c> makes the sequence repeatable, which keeps tests stable.
/// </summary>
public sealed class NoiseGenerator
{
    private readonly NoiseKind kind;
    private readonly Random random;

    // Filter memory for pink noise (three "leaky" averages of the white signal).
    private double b0, b1, b2;

    // Current position of the brown random walk.
    private double walk;

    public NoiseGenerator(NoiseKind kind, int seed)
    {
        this.kind = kind;
        random = new Random(seed);
    }

    public float Next()
    {
        var white = random.NextDouble() * 2 - 1;
        var value = kind switch
        {
            NoiseKind.Pink => NextPink(white),
            NoiseKind.Brown => NextBrown(white),
            NoiseKind.White => white,
            _ => 0,
        };
        return (float)Math.Clamp(value, -1, 1);
    }

    private double NextPink(double white)
    {
        b0 = 0.99765 * b0 + white * 0.0990460;
        b1 = 0.96300 * b1 + white * 0.2965164;
        b2 = 0.57000 * b2 + white * 1.0526913;
        return (b0 + b1 + b2 + white * 0.1848) * 0.25;
    }

    private double NextBrown(double white)
    {
        // Dividing by 1.02 gently pulls the walk back toward 0, so it never drifts off.
        walk = (walk + 0.02 * white) / 1.02;
        return walk * 3.5;
    }
}
