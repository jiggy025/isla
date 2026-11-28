using System.Runtime.InteropServices;
using Isla.Audio;

namespace Isla.Tests;

public class SpectrumAnalyzerTests
{
    private static float[] MakeSine(double frequencyHz, int sampleRate, int sampleCount, float amplitude = 0.8f)
    {
        var samples = new float[sampleCount];
        var step = 2.0 * Math.PI * frequencyHz / sampleRate;
        for (var i = 0; i < sampleCount; i++)
        {
            samples[i] = (float)(Math.Sin(step * i) * amplitude);
        }
        return samples;
    }

    [Theory]
    [InlineData(100.0, 0)]
    [InlineData(400.0, 1)]
    [InlineData(1500.0, 2)]
    [InlineData(4500.0, 3)]
    public void Pure_sine_wave_excites_its_matching_frequency_band_most(double frequencyHz, int expectedBand)
    {
        var analyzer = new SpectrumAnalyzer(sampleRate: 48_000);
        var sine = MakeSine(frequencyHz, 48_000, SpectrumAnalyzer.FftSize * 3);

        analyzer.ProcessFloat32(sine, channels: 1);

        Span<float> bands = stackalloc float[IAudioSpectrumSource.BandCount];
        analyzer.CopyBands(bands);

        Assert.True(bands[expectedBand] > 0.4f, $"Expected band {expectedBand} > 0.4, got {bands[expectedBand]}");
        for (var i = 0; i < bands.Length; i++)
        {
            if (i != expectedBand)
            {
                Assert.True(
                    bands[expectedBand] > bands[i] * 2f,
                    $"Expected band {expectedBand} ({bands[expectedBand]}) to dominate band {i} ({bands[i]})");
            }
        }
    }

    [Fact]
    public void DecayToSilence_smoothly_drops_active_bands_to_zero()
    {
        var analyzer = new SpectrumAnalyzer(48_000);
        analyzer.ProcessFloat32(MakeSine(400.0, 48_000, SpectrumAnalyzer.FftSize * 2), channels: 1);

        Span<float> before = stackalloc float[4];
        analyzer.CopyBands(before);
        Assert.True(before[1] > 0.3f);

        analyzer.DecayToSilence(0.5f);
        Span<float> mid = stackalloc float[4];
        analyzer.CopyBands(mid);
        Assert.True(mid[1] < before[1] && mid[1] > 0f);

        for (var i = 0; i < 30; i++)
        {
            analyzer.DecayToSilence(0.5f);
        }

        Span<float> after = stackalloc float[4];
        analyzer.CopyBands(after);
        Assert.All(after.ToArray(), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void ProcessBytes_handles_stereo_float32_and_int16_pcm()
    {
        var mono = MakeSine(1000.0, 48_000, SpectrumAnalyzer.FftSize * 2, amplitude: 0.7f);

        var stereoFloat = new float[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++)
        {
            stereoFloat[i * 2] = mono[i];
            stereoFloat[i * 2 + 1] = mono[i];
        }
        var floatBytes = MemoryMarshal.AsBytes(stereoFloat.AsSpan());

        var floatAnalyzer = new SpectrumAnalyzer(48_000);
        floatAnalyzer.ProcessBytes(floatBytes, floatBytes.Length, channels: 2, bitsPerSample: 32, isFloat: true);

        Span<float> floatBands = stackalloc float[4];
        floatAnalyzer.CopyBands(floatBands);
        Assert.True(floatBands[2] > 0.4f);

        var stereoInt16 = new short[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++)
        {
            var s = (short)(mono[i] * short.MaxValue);
            stereoInt16[i * 2] = s;
            stereoInt16[i * 2 + 1] = s;
        }
        var pcmBytes = MemoryMarshal.AsBytes(stereoInt16.AsSpan());

        var pcmAnalyzer = new SpectrumAnalyzer(48_000);
        pcmAnalyzer.ProcessBytes(pcmBytes, pcmBytes.Length, channels: 2, bitsPerSample: 16, isFloat: false);

        Span<float> pcmBands = stackalloc float[4];
        pcmAnalyzer.CopyBands(pcmBands);
        Assert.True(pcmBands[2] > 0.4f);
    }

    [Fact]
    public void Invalid_inputs_and_reset_do_not_throw_or_produce_nan()
    {
        var analyzer = new SpectrumAnalyzer(48_000);
        analyzer.ProcessFloat32([], channels: 2);
        analyzer.ProcessFloat32([1f, 2f], channels: 0);
        analyzer.ProcessInt16([], channels: 2);
        analyzer.ProcessBytes([], bytesRecorded: 0, channels: 2, bitsPerSample: 32, isFloat: true);
        analyzer.ProcessBytes([1, 2, 3], bytesRecorded: 3, channels: 2, bitsPerSample: 24, isFloat: false);

        analyzer.ProcessFloat32(MakeSine(400.0, 48_000, SpectrumAnalyzer.FftSize * 2), channels: 1);
        analyzer.Reset(44_100);

        Span<float> bands = stackalloc float[4];
        analyzer.CopyBands(bands);
        Assert.All(bands.ToArray(), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void NullAudioSpectrumSource_is_inactive_and_fills_zeros()
    {
        var source = NullAudioSpectrumSource.Instance;
        source.SetActive(true);
        source.Restart();

        Span<float> bands = [0.9f, 0.8f, 0.7f, 0.6f];
        source.ReadBands(bands);

        Assert.False(source.IsActive);
        Assert.All(bands.ToArray(), v => Assert.Equal(0f, v));
    }
}
