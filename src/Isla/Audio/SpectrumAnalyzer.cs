using System.Runtime.InteropServices;

namespace Isla.Audio;

/// <summary>
/// Allocation-free 512-point Hann-windowed FFT analyzer that buckets PCM audio
/// into four musically spaced frequency bands with adaptive auto-gain and
/// fast-attack / smooth-decay envelope smoothing.
/// </summary>
public sealed class SpectrumAnalyzer
{
    public const int BandCount = IAudioSpectrumSource.BandCount;
    public const int FftSize = 512;

    private const float LogGain = 20f;
    private const float PeakDecay = 0.992f;
    private const float NoiseFloor = 0.08f;
    private const float AttackAlpha = 0.55f;
    private const float ReleaseAlpha = 0.22f;
    private const float ZeroSnapThreshold = 0.01f;

    private static readonly (double LowHz, double HighHz)[] BandEdgesHz =
    [
        (60.0, 220.0),
        (220.0, 750.0),
        (750.0, 2400.0),
        (2400.0, 8000.0),
    ];

    private readonly float[] hannWindow = new float[FftSize];
    private readonly float[] monoBuffer = new float[FftSize];
    private readonly float[] fftReal = new float[FftSize];
    private readonly float[] fftImag = new float[FftSize];
    private readonly (int StartBin, int EndBin)[] bandBins = new (int, int)[BandCount];
    private readonly float[] rawBands = new float[BandCount];
    private readonly float[] currentBands = new float[BandCount];

    private int bufferIndex;
    private float adaptivePeak = NoiseFloor;

    public SpectrumAnalyzer(int sampleRate = 48_000)
    {
        for (var i = 0; i < FftSize; i++)
        {
            hannWindow[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
        }

        Reset(sampleRate);
    }

    /// <summary>Recomputes FFT bin boundaries for <paramref name="sampleRate"/> and clears all state.</summary>
    public void Reset(int sampleRate)
    {
        var effectiveRate = sampleRate > 0 ? sampleRate : 48_000;
        var half = FftSize / 2;
        var previousEnd = 0;

        for (var b = 0; b < BandCount; b++)
        {
            var (lowHz, highHz) = BandEdgesHz[b];
            var start = (int)Math.Ceiling(lowHz * FftSize / effectiveRate);
            start = Math.Clamp(Math.Max(start, previousEnd + 1), 1, half - 1);

            var end = (int)Math.Floor(highHz * FftSize / effectiveRate);
            end = Math.Clamp(end, start, half - 1);

            bandBins[b] = (start, end);
            previousEnd = end;
        }

        bufferIndex = 0;
        adaptivePeak = NoiseFloor;
        Array.Clear(monoBuffer);
        Array.Clear(currentBands);
    }

    public void ProcessBytes(ReadOnlySpan<byte> buffer, int bytesRecorded, int channels, int bitsPerSample, bool isFloat)
    {
        if (bytesRecorded <= 0 || channels <= 0)
        {
            return;
        }

        var slice = buffer[..Math.Min(bytesRecorded, buffer.Length)];
        if (isFloat && bitsPerSample == 32)
        {
            ProcessFloat32(MemoryMarshal.Cast<byte, float>(slice), channels);
        }
        else if (!isFloat && bitsPerSample == 16)
        {
            ProcessInt16(MemoryMarshal.Cast<byte, short>(slice), channels);
        }
    }

    public void ProcessFloat32(ReadOnlySpan<float> interleaved, int channels)
    {
        if (interleaved.IsEmpty || channels <= 0)
        {
            return;
        }

        var invChannels = 1f / channels;
        var frameCount = interleaved.Length / channels;
        for (var f = 0; f < frameCount; f++)
        {
            var sum = 0f;
            var offset = f * channels;
            for (var c = 0; c < channels; c++)
            {
                var sample = interleaved[offset + c];
                if (float.IsFinite(sample))
                {
                    sum += sample;
                }
            }

            PushMonoSample(sum * invChannels);
        }
    }

    public void ProcessInt16(ReadOnlySpan<short> interleaved, int channels)
    {
        if (interleaved.IsEmpty || channels <= 0)
        {
            return;
        }

        var scale = 1f / (channels * 32768f);
        var frameCount = interleaved.Length / channels;
        for (var f = 0; f < frameCount; f++)
        {
            var sum = 0;
            var offset = f * channels;
            for (var c = 0; c < channels; c++)
            {
                sum += interleaved[offset + c];
            }

            PushMonoSample(sum * scale);
        }
    }

    /// <summary>Smoothly decays bands toward zero when no audio packets arrive.</summary>
    public void DecayToSilence(float factor = 0.75f)
    {
        var clamped = Math.Clamp(factor, 0f, 1f);
        adaptivePeak = MathF.Max(NoiseFloor, adaptivePeak * PeakDecay);
        for (var i = 0; i < BandCount; i++)
        {
            var next = currentBands[i] * clamped;
            currentBands[i] = next < ZeroSnapThreshold ? 0f : next;
        }
    }

    public void CopyBands(Span<float> destination)
    {
        var count = Math.Min(destination.Length, BandCount);
        for (var i = 0; i < count; i++)
        {
            destination[i] = currentBands[i];
        }
    }

    private void PushMonoSample(float sample)
    {
        monoBuffer[bufferIndex++] = sample;
        if (bufferIndex < FftSize)
        {
            return;
        }

        bufferIndex = 0;
        AnalyzeBlock();
    }

    private void AnalyzeBlock()
    {
        for (var i = 0; i < FftSize; i++)
        {
            fftReal[i] = monoBuffer[i] * hannWindow[i];
            fftImag[i] = 0f;
        }

        RunFft(fftReal, fftImag);

        var normScale = 2f / FftSize;
        var framePeak = 0f;

        for (var b = 0; b < BandCount; b++)
        {
            var (start, end) = bandBins[b];
            var sumSquares = 0f;
            var binCount = end - start + 1;

            for (var k = start; k <= end; k++)
            {
                var re = fftReal[k] * normScale;
                var im = fftImag[k] * normScale;
                sumSquares += re * re + im * im;
            }

            var rms = MathF.Sqrt(sumSquares / binCount);
            var compressed = MathF.Log10(1f + LogGain * rms);
            rawBands[b] = compressed;
            if (compressed > framePeak)
            {
                framePeak = compressed;
            }
        }

        adaptivePeak = MathF.Max(NoiseFloor, MathF.Max(framePeak, adaptivePeak * PeakDecay));

        for (var b = 0; b < BandCount; b++)
        {
            var target = Math.Clamp(rawBands[b] / adaptivePeak, 0f, 1f);
            var current = currentBands[b];
            var alpha = target > current ? AttackAlpha : ReleaseAlpha;
            var next = current + (target - current) * alpha;
            currentBands[b] = next < ZeroSnapThreshold ? 0f : next;
        }
    }

    private static void RunFft(float[] real, float[] imag)
    {
        var n = real.Length;

        // Bit-reversal permutation.
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }
            j ^= bit;

            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }

        // Iterative Cooley-Tukey butterflies.
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = -2f * MathF.PI / len;
            var wLenRe = MathF.Cos(angle);
            var wLenIm = MathF.Sin(angle);
            var halfLen = len >> 1;

            for (var i = 0; i < n; i += len)
            {
                var wRe = 1f;
                var wIm = 0f;

                for (var j = 0; j < halfLen; j++)
                {
                    var uRe = real[i + j];
                    var uIm = imag[i + j];
                    var vRe = real[i + j + halfLen] * wRe - imag[i + j + halfLen] * wIm;
                    var vIm = real[i + j + halfLen] * wIm + imag[i + j + halfLen] * wRe;

                    real[i + j] = uRe + vRe;
                    imag[i + j] = uIm + vIm;
                    real[i + j + halfLen] = uRe - vRe;
                    imag[i + j + halfLen] = uIm - vIm;

                    var nextWRe = wRe * wLenRe - wIm * wLenIm;
                    wIm = wRe * wLenIm + wIm * wLenRe;
                    wRe = nextWRe;
                }
            }
        }
    }
}
