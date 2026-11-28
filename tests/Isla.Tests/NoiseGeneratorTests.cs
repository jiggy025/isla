using Isla.Audio;

namespace Isla.Tests;

public class NoiseGeneratorTests
{
    private static float[] Samples(NoiseKind kind, int count = 44_100, int seed = 7)
    {
        var gen = new NoiseGenerator(kind, seed);
        var result = new float[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = gen.Next();
        }
        return result;
    }

    [Theory]
    [InlineData(NoiseKind.White)]
    [InlineData(NoiseKind.Pink)]
    [InlineData(NoiseKind.Brown)]
    public void Every_kind_stays_in_range_and_is_not_silent(NoiseKind kind)
    {
        var s = Samples(kind);

        Assert.All(s, x => Assert.InRange(x, -1f, 1f));
        var rms = Math.Sqrt(s.Average(x => (double)x * x));
        Assert.True(rms > 0.01, $"rms was {rms}");
    }

    [Fact]
    public void Same_seed_gives_same_samples() =>
        Assert.Equal(Samples(NoiseKind.Pink, 1000), Samples(NoiseKind.Pink, 1000));

    [Fact]
    public void Brown_changes_slowly_compared_to_white()
    {
        static double MeanStep(float[] s)
        {
            double sum = 0;
            for (var i = 1; i < s.Length; i++)
            {
                sum += Math.Abs(s[i] - s[i - 1]);
            }
            return sum / (s.Length - 1);
        }

        Assert.True(MeanStep(Samples(NoiseKind.Brown)) < MeanStep(Samples(NoiseKind.White)) / 4);
    }
}
