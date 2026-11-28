using Isla.Audio;

namespace Isla.Tests;

public class WasapiSpectrumSourceTests
{
    private static ErrorLog TempLog()
    {
        var dir = Path.Combine(Path.GetTempPath(), "IslaTests_" + Guid.NewGuid().ToString("N"));
        return new ErrorLog(dir);
    }

    [Fact]
    public void Starts_inactive_and_reads_zeros()
    {
        using var source = new WasapiSpectrumSource(TempLog());

        Assert.False(source.IsActive);

        Span<float> bands = [1f, 1f, 1f, 1f];
        source.ReadBands(bands);

        Assert.All(bands.ToArray(), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void Inactive_stop_and_restart_are_safe_noops()
    {
        using var source = new WasapiSpectrumSource(TempLog());

        source.SetActive(false);
        source.Restart();

        Assert.False(source.IsActive);
    }

    [Fact]
    public void Disposed_source_ignores_activation_and_reads_zeros()
    {
        var source = new WasapiSpectrumSource(TempLog());
        source.Dispose();
        source.Dispose(); // idempotent

        source.SetActive(true);

        Assert.False(source.IsActive);
        Span<float> bands = [0.5f, 0.5f, 0.5f, 0.5f];
        source.ReadBands(bands);
        Assert.All(bands.ToArray(), v => Assert.Equal(0f, v));
    }
}
