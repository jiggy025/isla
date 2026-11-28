# Collapsed Music Beat Bars Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add real audio-reactive 4-band music beat bars to Isla's collapsed `NowPlaying` pill, tinted with a contrast-checked album-art accent color and strictly gated so capture and animation cost zero CPU when idle.

**Architecture:** Split signal processing (`SpectrumAnalyzer`), WASAPI loopback capture (`WasapiSpectrumSource` behind `IAudioSpectrumSource`), and album-art color extraction (`AlbumAccentColor`) into small, pure, unit-testable units. Wire visualizer gating and theme background updates through `NowPlayingWidgetViewModel` and `App.xaml.cs`, and render 4 vertically centered pill bars at ~30 fps inside `NowPlayingCollapsedView`.

**Tech Stack:** C# / .NET 10 WPF (`net10.0-windows10.0.19041.0`), `NAudio.Wasapi` 2.2.1, `CommunityToolkit.Mvvm` 8.4.0, xUnit 2.9.3.

**Design Spec:** `docs/superpowers/specs/2026-11-28-collapsed-music-beat-bars-design.md`

---

## File Map

| Action | Path | Responsibility |
|---|---|---|
| Create | `src/Isla/Audio/IAudioSpectrumSource.cs` | 4-band spectrum source interface + `NullAudioSpectrumSource` singleton. |
| Create | `src/Isla/Audio/SpectrumAnalyzer.cs` | Pure, allocation-free Hann-windowed 512-pt FFT into 4 log-compressed, auto-gained, envelope-smoothed frequency bands. |
| Create | `src/Isla/Audio/WasapiSpectrumSource.cs` | `WasapiLoopbackCapture` wrapper with device-switch restart, 80 ms silence decay, and `ErrorLog` fault isolation. |
| Create | `src/Isla/Widgets/NowPlaying/AlbumAccentColor.cs` | Pure HSL hue-bucket accent extractor with WCAG >= 4.5:1 lightness adjustment against pill background. |
| Modify | `src/Isla/Widgets/NowPlaying/NowPlayingWidgetViewModel.cs` | Adds `AccentBrush`, `IsVisualizerActive`, `SetVisualizerActive`, `SetPillBackground`, `ReadSpectrumBands`, and optional DI parameters. |
| Modify | `src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml` | 3-column `[Art] [Title…] [||||]` layout with album-art fallback glyph and `AccentBrush` → `IslaForeground` fallback trigger. |
| Modify | `src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml.cs` | ~30 fps `DispatcherTimer` active only while loaded, visible, and `IsVisualizerActive`; resets bars to 3 px when idle. |
| Modify | `src/Isla/App.xaml.cs` | Wires `WasapiSpectrumSource`, device-change restart, pill background sync, zero-idle `SyncMediaVisualizer()`, and disposal on exit. |
| Create | `tests/Isla.Tests/SpectrumAnalyzerTests.cs` | Unit tests for frequency-band separation, silence decay, stereo/PCM decoding, and edge-case safety. |
| Create | `tests/Isla.Tests/WasapiSpectrumSourceTests.cs` | Hardware-free lifecycle tests for `WasapiSpectrumSource`. |
| Create | `tests/Isla.Tests/AlbumAccentColorTests.cs` | Unit tests for vibrant color extraction, monochrome fallback, and dark/light pill WCAG contrast. |
| Modify | `tests/Isla.Tests/NowPlayingWidgetViewModelTests.cs` | Unit tests for visualizer gating, pause/resume deactivation, and `AccentBrush` updates/fallback. |
| Modify | `tests/Isla.Tests/XamlHygieneTests.cs` | Structural hygiene test verifying `NowPlayingCollapsedView` bars and `IslaForeground` fallback. |

---

### Task 1: `IAudioSpectrumSource` and `SpectrumAnalyzer`

**Files:**
- Create: `src/Isla/Audio/IAudioSpectrumSource.cs`
- Create: `src/Isla/Audio/SpectrumAnalyzer.cs`
- Test: `tests/Isla.Tests/SpectrumAnalyzerTests.cs`

- [ ] **Step 1: Write failing unit tests for `SpectrumAnalyzer` and `NullAudioSpectrumSource`**

Create `tests/Isla.Tests/SpectrumAnalyzerTests.cs`:

```csharp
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
```

- [ ] **Step 2: Run test to verify it fails to compile**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter SpectrumAnalyzerTests`
Expected: Build failure (`IAudioSpectrumSource`, `SpectrumAnalyzer`, `NullAudioSpectrumSource` not found).

- [ ] **Step 3: Implement `IAudioSpectrumSource.cs` and `SpectrumAnalyzer.cs`**

Create `src/Isla/Audio/IAudioSpectrumSource.cs`:

```csharp
namespace Isla.Audio;

/// <summary>
/// Provides normalized real-time audio spectrum band levels in [0, 1] for
/// music visualization. An interface so view models stay hardware-free in tests.
/// </summary>
public interface IAudioSpectrumSource : IDisposable
{
    public const int BandCount = 4;

    /// <summary>True while live audio capture is currently running.</summary>
    bool IsActive { get; }

    /// <summary>Starts or stops live audio capture immediately.</summary>
    void SetActive(bool active);

    /// <summary>Copies up to <see cref="BandCount"/> normalized levels into <paramref name="destination"/>.</summary>
    void ReadBands(Span<float> destination);

    /// <summary>Rebinds capture to the current default output device when active.</summary>
    void Restart();
}

/// <summary>No-op spectrum source used by tests and headless instances.</summary>
public sealed class NullAudioSpectrumSource : IAudioSpectrumSource
{
    public static NullAudioSpectrumSource Instance { get; } = new();

    private NullAudioSpectrumSource() { }

    public bool IsActive => false;

    public void SetActive(bool active) { }

    public void ReadBands(Span<float> destination) => destination.Clear();

    public void Restart() { }

    public void Dispose() { }
}
```

Create `src/Isla/Audio/SpectrumAnalyzer.cs`:

```csharp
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
```

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter SpectrumAnalyzerTests`
Expected: Passed (8/8 tests — 4 theory cases + 4 facts).

- [ ] **Step 5: Commit**

```powershell
git add src/Isla/Audio/IAudioSpectrumSource.cs src/Isla/Audio/SpectrumAnalyzer.cs tests/Isla.Tests/SpectrumAnalyzerTests.cs
git commit -m "feat: add 4-band FFT SpectrumAnalyzer and IAudioSpectrumSource"
```

---

### Task 2: `WasapiSpectrumSource`

**Files:**
- Create: `src/Isla/Audio/WasapiSpectrumSource.cs`
- Test: `tests/Isla.Tests/WasapiSpectrumSourceTests.cs`

- [ ] **Step 1: Write failing lifecycle tests for `WasapiSpectrumSource`**

Create `tests/Isla.Tests/WasapiSpectrumSourceTests.cs`:

```csharp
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
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter WasapiSpectrumSourceTests`
Expected: Build failure (`WasapiSpectrumSource` not found).

- [ ] **Step 3: Implement `WasapiSpectrumSource.cs`**

Create `src/Isla/Audio/WasapiSpectrumSource.cs`:

```csharp
using System.Diagnostics;
using NAudio.Wave;

namespace Isla.Audio;

/// <summary>
/// Captures default output audio via WASAPI loopback strictly while active,
/// feeding <see cref="SpectrumAnalyzer"/> for the collapsed music beat bars.
/// Every NAudio/COM call is guarded and logged so audio glitches never crash Isla.
/// </summary>
public sealed class WasapiSpectrumSource : IAudioSpectrumSource
{
    private const double SilenceTimeoutMs = 80.0;
    private const int MaxConsecutiveRestarts = 3;

    private readonly ErrorLog log;
    private readonly SynchronizationContext? ui;
    private readonly object lifecycleLock = new();
    private readonly object bandLock = new();
    private readonly SpectrumAnalyzer analyzer = new();

    private WasapiLoopbackCapture? capture;
    private bool captureRunning;
    private bool wantedActive;
    private bool disposed;
    private int restartsInARow;
    private long lastDataTicks;

    public WasapiSpectrumSource(ErrorLog log)
    {
        this.log = log;
        ui = SynchronizationContext.Current;
    }

    public bool IsActive
    {
        get
        {
            lock (lifecycleLock)
            {
                return capture is not null;
            }
        }
    }

    public void SetActive(bool active)
    {
        lock (lifecycleLock)
        {
            if (disposed)
            {
                return;
            }

            if (active == wantedActive && (!active || capture is not null))
            {
                return;
            }

            wantedActive = active;
            if (!active)
            {
                restartsInARow = 0;
                StopCaptureLocked();
                return;
            }

            restartsInARow = 0;
            StartCaptureLocked();
        }
    }

    public void Restart()
    {
        lock (lifecycleLock)
        {
            if (disposed || !wantedActive)
            {
                return;
            }

            StopCaptureLocked();
            StartCaptureLocked();
        }
    }

    public void ReadBands(Span<float> destination)
    {
        if (destination.IsEmpty)
        {
            return;
        }

        lock (bandLock)
        {
            if (!captureRunning)
            {
                destination.Clear();
                return;
            }

            if (lastDataTicks == 0
                || Stopwatch.GetElapsedTime(lastDataTicks).TotalMilliseconds > SilenceTimeoutMs)
            {
                analyzer.DecayToSilence();
            }

            analyzer.CopyBands(destination);
        }
    }

    public void Dispose()
    {
        lock (lifecycleLock)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            wantedActive = false;
            StopCaptureLocked();
        }
    }

    private void StartCaptureLocked()
    {
        StopCaptureLocked();

        WasapiLoopbackCapture? created = null;
        try
        {
            created = new WasapiLoopbackCapture();
            var format = created.WaveFormat;
            lock (bandLock)
            {
                analyzer.Reset(format.SampleRate);
                lastDataTicks = 0;
            }

            created.DataAvailable += OnDataAvailable;
            created.RecordingStopped += OnRecordingStopped;
            capture = created;
            lock (bandLock)
            {
                captureRunning = true;
            }
            created.StartRecording();
        }
        catch (Exception ex)
        {
            log.Append(ex);
            capture = null;
            lock (bandLock)
            {
                captureRunning = false;
            }
            if (created is not null)
            {
                try
                {
                    created.DataAvailable -= OnDataAvailable;
                    created.RecordingStopped -= OnRecordingStopped;
                    created.Dispose();
                }
                catch (Exception cleanupEx)
                {
                    log.Append(cleanupEx);
                }
            }
        }
    }

    private void StopCaptureLocked()
    {
        var old = capture;
        capture = null; // cleared before StopRecording so RecordingStopped treats it as replaced

        lock (bandLock)
        {
            captureRunning = false;
            analyzer.Reset(48_000);
            lastDataTicks = 0;
        }

        if (old is null)
        {
            return;
        }

        try
        {
            old.DataAvailable -= OnDataAvailable;
            old.RecordingStopped -= OnRecordingStopped;
            old.StopRecording();
            old.Dispose();
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || sender is not WasapiLoopbackCapture source)
        {
            return;
        }

        var format = source.WaveFormat;
        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat;

        lock (bandLock)
        {
            if (!ReferenceEquals(sender, capture))
            {
                return;
            }

            analyzer.ProcessBytes(e.Buffer, e.BytesRecorded, format.Channels, format.BitsPerSample, isFloat);
            lastDataTicks = Stopwatch.GetTimestamp();
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null)
        {
            return;
        }

        bool shouldRestart;
        lock (lifecycleLock)
        {
            if (!ReferenceEquals(sender, capture) || disposed || !wantedActive)
            {
                return;
            }

            log.Append(e.Exception);
            shouldRestart = restartsInARow < MaxConsecutiveRestarts;
            if (shouldRestart)
            {
                restartsInARow++;
            }
            else
            {
                StopCaptureLocked();
            }
        }

        if (!shouldRestart)
        {
            return;
        }

        // Rebind outside NAudio's callback thread (mirrors NAudioSoundPlayer).
        if (ui is null)
        {
            Task.Run(Restart);
        }
        else
        {
            ui.Post(_ => Restart(), null);
        }
    }
}
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter WasapiSpectrumSourceTests`
Expected: Passed (3/3 tests).

- [ ] **Step 5: Commit**

```powershell
git add src/Isla/Audio/WasapiSpectrumSource.cs tests/Isla.Tests/WasapiSpectrumSourceTests.cs
git commit -m "feat: add WasapiSpectrumSource loopback audio capture"
```

---

### Task 3: `AlbumAccentColor` Extractor

**Files:**
- Create: `src/Isla/Widgets/NowPlaying/AlbumAccentColor.cs`
- Test: `tests/Isla.Tests/AlbumAccentColorTests.cs`

- [ ] **Step 1: Write failing unit tests for `AlbumAccentColor`**

Create `tests/Isla.Tests/AlbumAccentColorTests.cs`:

```csharp
using System.Windows.Media;
using Isla.Widgets.NowPlaying;

namespace Isla.Tests;

public class AlbumAccentColorTests
{
    private static readonly Color BlackPill = Color.FromRgb(0x0E, 0x0E, 0x0E);
    private static readonly Color LightPill = Color.FromRgb(0xF2, 0xF2, 0xF2);

    private static byte[] SolidBgra(Color c, int pixelCount = 64)
    {
        var bytes = new byte[pixelCount * 4];
        for (var i = 0; i < pixelCount; i++)
        {
            bytes[i * 4] = c.B;
            bytes[i * 4 + 1] = c.G;
            bytes[i * 4 + 2] = c.R;
            bytes[i * 4 + 3] = c.A;
        }
        return bytes;
    }

    [Fact]
    public void Vibrant_green_cover_extracts_greenish_accent()
    {
        var pixels = SolidBgra(Color.FromRgb(0x1D, 0xB9, 0x54));

        var accent = AlbumAccentColor.TryExtract(pixels, 64, BlackPill);

        Assert.NotNull(accent);
        Assert.True(accent.Value.G > accent.Value.R && accent.Value.G > accent.Value.B);
        Assert.True(AlbumAccentColor.ContrastRatio(accent.Value, BlackPill) >= 4.5);
    }

    [Fact]
    public void Monochrome_gray_and_transparent_art_return_null()
    {
        Assert.Null(AlbumAccentColor.TryExtract(SolidBgra(Color.FromRgb(0x80, 0x80, 0x80)), 64, BlackPill));
        Assert.Null(AlbumAccentColor.TryExtract(SolidBgra(Colors.White), 64, BlackPill));
        Assert.Null(AlbumAccentColor.TryExtract(SolidBgra(Colors.Black), 64, BlackPill));
        Assert.Null(AlbumAccentColor.TryExtract(SolidBgra(Color.FromArgb(0, 255, 0, 0)), 64, BlackPill));
        Assert.Null(AlbumAccentColor.TryExtract([], 0, BlackPill));
    }

    [Fact]
    public void Dark_saturated_art_is_lifted_for_contrast_on_dark_pill()
    {
        var darkBlue = Color.FromRgb(0x10, 0x1A, 0x60);

        var accent = AlbumAccentColor.TryExtract(SolidBgra(darkBlue), 64, BlackPill);

        Assert.NotNull(accent);
        Assert.True(
            AlbumAccentColor.ContrastRatio(accent.Value, BlackPill) >= 4.5,
            $"Expected >= 4.5 contrast against dark pill, got {AlbumAccentColor.ContrastRatio(accent.Value, BlackPill):F2}");
    }

    [Fact]
    public void Bright_saturated_art_is_darkened_for_contrast_on_light_pill()
    {
        var brightYellow = Color.FromRgb(0xFF, 0xEE, 0x44);

        var accent = AlbumAccentColor.TryExtract(SolidBgra(brightYellow), 64, LightPill);

        Assert.NotNull(accent);
        Assert.True(
            AlbumAccentColor.ContrastRatio(accent.Value, LightPill) >= 4.5,
            $"Expected >= 4.5 contrast against light pill, got {AlbumAccentColor.ContrastRatio(accent.Value, LightPill):F2}");
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter AlbumAccentColorTests`
Expected: Build failure (`AlbumAccentColor` not found).

- [ ] **Step 3: Implement `AlbumAccentColor.cs`**

Create `src/Isla/Widgets/NowPlaying/AlbumAccentColor.cs`:

```csharp
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Isla.Widgets.NowPlaying;

/// <summary>
/// Extracts a vibrant, readable accent colour from album art for the collapsed
/// music beat bars, adjusting lightness so WCAG contrast against the pill
/// background is at least 4.5:1. Returns null for monochrome or missing art.
/// </summary>
public static class AlbumAccentColor
{
    private const int HueBuckets = 12;
    private const int TargetSamples = 400;
    private const double MinContrast = 4.5;
    private const double MinSaturation = 0.22;
    private const double MinLightness = 0.12;
    private const double MaxLightness = 0.90;
    private const double MinBucketWeight = 0.15;

    /// <summary>Extracts an accent colour from a WPF <see cref="BitmapSource"/>.</summary>
    public static Color? TryExtract(BitmapSource? bitmap, Color pillBackground)
    {
        if (bitmap is null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
        {
            return null;
        }

        try
        {
            BitmapSource bgra = bitmap.Format == PixelFormats.Bgra32
                ? bitmap
                : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

            var width = bgra.PixelWidth;
            var height = bgra.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);

            return TryExtract(pixels, width * height, pillBackground);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Pure pixel-buffer overload (BGRA32) for deterministic unit testing.</summary>
    public static Color? TryExtract(ReadOnlySpan<byte> bgra32Pixels, int pixelCount, Color pillBackground)
    {
        if (pixelCount <= 0 || bgra32Pixels.Length < pixelCount * 4)
        {
            return null;
        }

        var step = Math.Max(1, pixelCount / TargetSamples);
        Span<double> weights = stackalloc double[HueBuckets];
        Span<double> sumR = stackalloc double[HueBuckets];
        Span<double> sumG = stackalloc double[HueBuckets];
        Span<double> sumB = stackalloc double[HueBuckets];

        for (var p = 0; p < pixelCount; p += step)
        {
            var offset = p * 4;
            var a = bgra32Pixels[offset + 3];
            if (a < 128)
            {
                continue;
            }

            var b = bgra32Pixels[offset];
            var g = bgra32Pixels[offset + 1];
            var r = bgra32Pixels[offset + 2];

            RgbToHsl(r, g, b, out var h, out var s, out var l);
            if (s < MinSaturation || l < MinLightness || l > MaxLightness)
            {
                continue;
            }

            var bucket = (int)(h / (360.0 / HueBuckets)) % HueBuckets;
            var weight = s * s * (1.0 - Math.Abs(2.0 * l - 1.0));
            weights[bucket] += weight;
            sumR[bucket] += r * weight;
            sumG[bucket] += g * weight;
            sumB[bucket] += b * weight;
        }

        var bestBucket = -1;
        var bestWeight = MinBucketWeight;
        for (var i = 0; i < HueBuckets; i++)
        {
            if (weights[i] > bestWeight)
            {
                bestWeight = weights[i];
                bestBucket = i;
            }
        }

        if (bestBucket < 0)
        {
            return null;
        }

        var avgR = (byte)Math.Clamp(Math.Round(sumR[bestBucket] / bestWeight), 0, 255);
        var avgG = (byte)Math.Clamp(Math.Round(sumG[bestBucket] / bestWeight), 0, 255);
        var avgB = (byte)Math.Clamp(Math.Round(sumB[bestBucket] / bestWeight), 0, 255);

        RgbToHsl(avgR, avgG, avgB, out var hue, out var sat, out var light);
        sat = Math.Clamp(Math.Max(sat, 0.45), 0.45, 0.90);

        return AdjustForContrast(hue, sat, light, pillBackground);
    }

    /// <summary>WCAG 2.1 contrast ratio between two opaque colours (1.0 to 21.0).</summary>
    public static double ContrastRatio(Color a, Color b)
    {
        var l1 = RelativeLuminance(a);
        var l2 = RelativeLuminance(b);
        var bright = Math.Max(l1, l2);
        var dark = Math.Min(l1, l2);
        return (bright + 0.05) / (dark + 0.05);
    }

    private static Color AdjustForContrast(double h, double s, double l, Color background)
    {
        var candidate = HslToColor(h, s, l);
        if (ContrastRatio(candidate, background) >= MinContrast)
        {
            return candidate;
        }

        var moveLighter = RelativeLuminance(background) <= 0.5;
        var step = moveLighter ? 0.02 : -0.02;
        var best = candidate;
        var bestContrast = ContrastRatio(candidate, background);

        for (var nextL = l + step; moveLighter ? nextL <= 0.88 : nextL >= 0.14; nextL += step)
        {
            var probe = HslToColor(h, s, nextL);
            var ratio = ContrastRatio(probe, background);
            if (ratio > bestContrast)
            {
                best = probe;
                bestContrast = ratio;
            }

            if (ratio >= MinContrast)
            {
                return probe;
            }
        }

        return best;
    }

    private static double RelativeLuminance(Color c)
    {
        static double Linear(byte channel)
        {
            var v = channel / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        var r = rByte / 255.0;
        var g = gByte / 255.0;
        var b = bByte / 255.0;

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        l = (max + min) / 2.0;

        if (delta < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = delta / (1.0 - Math.Abs(2.0 * l - 1.0));
        if (Math.Abs(max - r) < 1e-6)
        {
            h = 60.0 * (((g - b) / delta) % 6.0);
        }
        else if (Math.Abs(max - g) < 1e-6)
        {
            h = 60.0 * (((b - r) / delta) + 2.0);
        }
        else
        {
            h = 60.0 * (((r - g) / delta) + 4.0);
        }

        if (h < 0)
        {
            h += 360.0;
        }
    }

    private static Color HslToColor(double h, double s, double l)
    {
        var c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        var x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        var m = l - c / 2.0;

        var (r1, g1, b1) = h switch
        {
            < 60.0 => (c, x, 0.0),
            < 120.0 => (x, c, 0.0),
            < 180.0 => (0.0, c, x),
            < 240.0 => (0.0, x, c),
            < 300.0 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };

        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255));
    }
}
```

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter AlbumAccentColorTests`
Expected: Passed (4/4 tests).

- [ ] **Step 5: Commit**

```powershell
git add src/Isla/Widgets/NowPlaying/AlbumAccentColor.cs tests/Isla.Tests/AlbumAccentColorTests.cs
git commit -m "feat: add AlbumAccentColor contrast-checked extractor"
```

---

### Task 4: `NowPlayingWidgetViewModel` Visualizer Gating & Accent Brush

**Files:**
- Modify: `src/Isla/Widgets/NowPlaying/NowPlayingWidgetViewModel.cs`
- Test: `tests/Isla.Tests/NowPlayingWidgetViewModelTests.cs`

- [ ] **Step 1: Add failing tests to `NowPlayingWidgetViewModelTests.cs`**

Add `using Isla.Audio;` to the top of `tests/Isla.Tests/NowPlayingWidgetViewModelTests.cs`, then append a `FakeSpectrumSource` helper and 4 new tests inside `NowPlayingWidgetViewModelTests`:

```csharp
    private sealed class FakeSpectrumSource : IAudioSpectrumSource
    {
        public bool IsActive { get; private set; }
        public List<bool> ActiveCalls { get; } = [];
        public float[] NextBands { get; set; } = [0.2f, 0.5f, 0.8f, 0.4f];

        public void SetActive(bool active)
        {
            IsActive = active;
            ActiveCalls.Add(active);
        }

        public void ReadBands(Span<float> destination)
        {
            var count = Math.Min(destination.Length, NextBands.Length);
            for (var i = 0; i < count; i++)
            {
                destination[i] = NextBands[i];
            }
        }

        public void Restart() { }
        public void Dispose() { }
    }

    [Fact]
    public void Visualizer_activates_only_when_host_requests_it_and_track_is_playing()
    {
        var spectrum = new FakeSpectrumSource();
        source = new FakeMediaSource(Song("Blue", "Yung Kai", playing: false));
        var vm = new NowPlayingWidgetViewModel(source, clock, spectrumSource: spectrum);

        vm.SetVisualizerActive(true);
        Assert.False(vm.IsVisualizerActive);
        Assert.False(spectrum.IsActive);

        source.Set(Song("Blue", "Yung Kai", playing: true));
        Assert.True(vm.IsVisualizerActive);
        Assert.True(spectrum.IsActive);

        vm.SetVisualizerActive(false);
        Assert.False(vm.IsVisualizerActive);
        Assert.False(spectrum.IsActive);
    }

    [Fact]
    public void Pausing_or_ending_session_immediately_stops_visualizer_capture()
    {
        var spectrum = new FakeSpectrumSource();
        source = new FakeMediaSource(Song("Blue", "Yung Kai", playing: true));
        var vm = new NowPlayingWidgetViewModel(source, clock, spectrumSource: spectrum);

        vm.SetVisualizerActive(true);
        Assert.True(vm.IsVisualizerActive);
        Assert.True(spectrum.IsActive);

        source.Set(Song("Blue", "Yung Kai", playing: false));
        Assert.False(vm.IsVisualizerActive);
        Assert.False(spectrum.IsActive);

        source.Set(Song("Blue", "Yung Kai", playing: true));
        Assert.True(vm.IsVisualizerActive);
        Assert.True(spectrum.IsActive);

        source.Set(MediaSnapshot.None);
        Assert.False(vm.IsVisualizerActive);
        Assert.False(spectrum.IsActive);
    }

    [Fact]
    public void ReadSpectrumBands_forwards_to_spectrum_source()
    {
        var spectrum = new FakeSpectrumSource { NextBands = [0.1f, 0.4f, 0.7f, 0.9f] };
        source = new FakeMediaSource(Song("Blue", "Yung Kai", playing: true));
        var vm = new NowPlayingWidgetViewModel(source, clock, spectrumSource: spectrum);

        Span<float> bands = stackalloc float[4];
        vm.ReadSpectrumBands(bands);

        Assert.Equal([0.1f, 0.4f, 0.7f, 0.9f], bands.ToArray());
    }

    [Fact]
    public void AccentBrush_updates_when_art_or_pill_background_changes_and_clears_when_session_ends()
    {
        var img1 = new DrawingImage();
        var img2 = new DrawingImage();
        var brush1 = new SolidColorBrush(Colors.LimeGreen);
        var brush2 = new SolidColorBrush(Colors.DeepSkyBlue);
        var calls = 0;

        source = new FakeMediaSource(Song("Blue", "Yung Kai", playing: true) with { Thumbnail = [1] });
        var vm = new NowPlayingWidgetViewModel(
            source,
            clock,
            bytes => bytes[0] == 1 ? img1 : img2,
            accentBrushFor: (img, bg) =>
            {
                calls++;
                if (ReferenceEquals(img, img1)) return bg == Colors.White ? brush2 : brush1;
                if (ReferenceEquals(img, img2)) return brush2;
                return null;
            });

        Assert.Same(brush1, vm.AccentBrush);
        Assert.Equal(1, calls);

        // Same thumbnail bytes (e.g. seek/pause): should not recompute accent.
        source.Set(source.Current with { Position = TimeSpan.FromSeconds(5) });
        Assert.Equal(1, calls);

        // Theme switch: recomputes accent for new background.
        vm.SetPillBackground(Colors.White);
        Assert.Same(brush2, vm.AccentBrush);
        Assert.Equal(2, calls);

        // Session ends: clears accent back to null.
        source.Set(MediaSnapshot.None);
        Assert.Null(vm.AccentBrush);
    }
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter NowPlayingWidgetViewModelTests`
Expected: Build failure (`SetVisualizerActive`, `IsVisualizerActive`, `ReadSpectrumBands`, `SetPillBackground`, `AccentBrush` not found).

- [ ] **Step 3: Update `NowPlayingWidgetViewModel.cs`**

Update `src/Isla/Widgets/NowPlaying/NowPlayingWidgetViewModel.cs` to add `using System.Windows.Media.Imaging;` and `using Isla.Audio;`, add optional `spectrumSource` and `accentBrushFor` constructor parameters, and implement `AccentBrush`, `IsVisualizerActive`, `SetVisualizerActive`, `SetPillBackground`, and `ReadSpectrumBands`:

```csharp
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Audio;
using Isla.Widgets.ClockBattery;

namespace Isla.Widgets.NowPlaying;

/// <summary>
/// The Now Playing widget. Turns <see cref="MediaSnapshot"/>s into display text,
/// keeps the seek position moving between updates, and asks the island to peek
/// when a new track starts. It owns the collapsed pill only while playing.
/// </summary>
public sealed class NowPlayingWidgetViewModel : ObservableObject, IWidget, IPeekSource
{
    private readonly IMediaSource source;
    private readonly IClock clock;
    private readonly Func<byte[], ImageSource?> imageFor;
    private readonly IAudioSpectrumSource spectrumSource;
    private readonly Func<ImageSource?, Color, Brush?> accentBrushFor;

    private MediaSnapshot snapshot;
    private byte[]? lastThumbnail;
    private Color pillBackground = Color.FromRgb(0x0E, 0x0E, 0x0E);
    private bool hostWantsVisualizer;

    public NowPlayingWidgetViewModel(
        IMediaSource source,
        IClock clock,
        Func<byte[], ImageSource?>? imageFor = null,
        IAudioSpectrumSource? spectrumSource = null,
        Func<ImageSource?, Color, Brush?>? accentBrushFor = null)
    {
        this.source = source;
        this.clock = clock;
        this.imageFor = imageFor ?? (_ => null);
        this.spectrumSource = spectrumSource ?? NullAudioSpectrumSource.Instance;
        this.accentBrushFor = accentBrushFor ?? DefaultAccentBrushFor;
        snapshot = source.Current; // before the commands: their CanExecute reads it

        // AsyncRelayCommand: like RelayCommand, but for methods that return a Task.
        // The second argument decides whether the button is enabled.
        PlayPauseCommand = new AsyncRelayCommand(() => source.PlayPauseAsync(), () => snapshot.CanPlayPause);
        NextCommand = new AsyncRelayCommand(() => source.NextAsync(), () => snapshot.CanNext);
        PreviousCommand = new AsyncRelayCommand(() => source.PreviousAsync(), () => snapshot.CanPrevious);
        SeekCommand = new AsyncRelayCommand<double>(
            fraction => source.SeekAsync(TimeSpan.FromTicks((long)(snapshot.Duration.Ticks * Math.Clamp(fraction, 0, 1)))),
            _ => snapshot.CanSeek && snapshot.Duration > TimeSpan.Zero);

        Apply(snapshot);
        source.Changed += (_, _) => OnSourceChanged();
    }

    public string Id => "media";
    public string Title => "Now Playing";
    public int Priority => WidgetPriority.Media;

    public event EventHandler? PeekRequested;

    public IAsyncRelayCommand PlayPauseCommand { get; }
    public IAsyncRelayCommand NextCommand { get; }
    public IAsyncRelayCommand PreviousCommand { get; }
    public IAsyncRelayCommand<double> SeekCommand { get; }

    private bool isActive;
    /// <summary>True only while something is actually playing.</summary>
    public bool IsActive { get => isActive; private set => SetProperty(ref isActive, value); }

    private bool hasSession;
    public bool HasSession { get => hasSession; private set => SetProperty(ref hasSession, value); }

    private string titleText = "";
    public string TitleText { get => titleText; private set => SetProperty(ref titleText, value); }

    private string artistText = "";
    public string ArtistText { get => artistText; private set => SetProperty(ref artistText, value); }

    private string appName = "";
    public string AppName { get => appName; private set => SetProperty(ref appName, value); }

    private bool isPlaying;
    public bool IsPlaying { get => isPlaying; private set => SetProperty(ref isPlaying, value); }

    private ImageSource? art;
    public ImageSource? Art { get => art; private set => SetProperty(ref art, value); }

    private Brush? accentBrush;
    /// <summary>Album-art accent brush for the collapsed beat bars, or null to fall back to theme foreground.</summary>
    public Brush? AccentBrush { get => accentBrush; private set => SetProperty(ref accentBrush, value); }

    private bool isVisualizerActive;
    /// <summary>True only while the collapsed Now Playing pill is visible and audio is playing.</summary>
    public bool IsVisualizerActive { get => isVisualizerActive; private set => SetProperty(ref isVisualizerActive, value); }

    private bool showTimeline;
    /// <summary>False for live streams (no duration) and when nothing plays.</summary>
    public bool ShowTimeline { get => showTimeline; private set => SetProperty(ref showTimeline, value); }

    private bool canSeek;
    /// <summary>Whether the app allows seeking (for the seek bar's IsEnabled).</summary>
    public bool CanSeek { get => canSeek; private set => SetProperty(ref canSeek, value); }

    private string positionText = "0:00";
    public string PositionText { get => positionText; private set => SetProperty(ref positionText, value); }

    private string durationText = "0:00";
    public string DurationText { get => durationText; private set => SetProperty(ref durationText, value); }

    private double progress;
    /// <summary>0..1 along the track, for the seek bar.</summary>
    public double Progress { get => progress; private set => SetProperty(ref progress, value); }

    private string collapsedText = "";
    public string CollapsedText { get => collapsedText; private set => SetProperty(ref collapsedText, value); }

    /// <summary>Moves the position forward; called every second while the expanded view is visible.</summary>
    public void Tick() => UpdatePosition();

    /// <summary>Tells the widget whether its collapsed pill is currently visible and eligible to animate.</summary>
    public void SetVisualizerActive(bool active)
    {
        hostWantsVisualizer = active;
        SyncVisualizer();
    }

    /// <summary>Updates the pill background colour used to guarantee beat-bar contrast.</summary>
    public void SetPillBackground(Color background)
    {
        if (pillBackground == background)
        {
            return;
        }

        pillBackground = background;
        AccentBrush = Art is not null ? accentBrushFor(Art, pillBackground) : null;
    }

    /// <summary>Reads the latest 4 normalized audio frequency-band levels into <paramref name="destination"/>.</summary>
    public void ReadSpectrumBands(Span<float> destination) => spectrumSource.ReadBands(destination);

    private void OnSourceChanged()
    {
        var previous = snapshot;
        snapshot = source.Current;
        Apply(snapshot);

        // Peek only for a genuinely new track that is playing. Pause/resume,
        // seeking or a repeat of the same snapshot keep the same title+artist.
        var newTrack = snapshot.Title != previous.Title || snapshot.Artist != previous.Artist;
        if (snapshot.HasSession && snapshot.IsPlaying && newTrack)
        {
            PeekRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Apply(MediaSnapshot s)
    {
        HasSession = s.HasSession;
        IsPlaying = s.HasSession && s.IsPlaying;
        // Browsers report an empty title between videos / during ads: show the app instead.
        var title = s.Title.Length > 0 ? s.Title : s.AppName;
        TitleText = s.HasSession ? title : "Nothing playing";
        ArtistText = s.HasSession ? s.Artist : "";
        AppName = s.AppName;
        CollapsedText = s.Artist.Length > 0 ? $"{title} — {s.Artist}" : title;
        ShowTimeline = s.HasSession && s.Duration > TimeSpan.Zero;
        CanSeek = ShowTimeline && s.CanSeek;
        DurationText = TimeFormat.Format(s.Duration);

        // Only decode the image and extract accent colour when the bytes actually changed.
        if (!ReferenceEquals(s.Thumbnail, lastThumbnail))
        {
            lastThumbnail = s.Thumbnail;
            Art = s.HasSession && s.Thumbnail is { Length: > 0 } bytes ? imageFor(bytes) : null;
            AccentBrush = Art is not null ? accentBrushFor(Art, pillBackground) : null;
        }
        if (!s.HasSession)
        {
            Art = null;
            AccentBrush = null;
        }

        UpdatePosition();
        SyncVisualizer();
        IsActive = IsPlaying; // last: the island re-picks the pill when this changes

        PlayPauseCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        SeekCommand.NotifyCanExecuteChanged();
    }

    private void SyncVisualizer()
    {
        var effective = hostWantsVisualizer && IsPlaying;
        if (effective != IsVisualizerActive || spectrumSource.IsActive != effective)
        {
            spectrumSource.SetActive(effective);
            IsVisualizerActive = effective;
        }
    }

    private static Brush? DefaultAccentBrushFor(ImageSource? image, Color background)
    {
        if (image is not BitmapSource bitmap)
        {
            return null;
        }

        var color = AlbumAccentColor.TryExtract(bitmap, background);
        if (color is null)
        {
            return null;
        }

        var brush = new SolidColorBrush(color.Value);
        brush.Freeze();
        return brush;
    }

    private void UpdatePosition()
    {
        var s = snapshot;
        var position = s.Position;
        if (s.HasSession && s.IsPlaying)
        {
            position += clock.Now - s.PositionUpdatedAt; // the app last told us this long ago
        }
        if (position < TimeSpan.Zero)
        {
            position = TimeSpan.Zero;
        }
        if (s.Duration > TimeSpan.Zero && position > s.Duration)
        {
            position = s.Duration;
        }

        PositionText = TimeFormat.Format(position);
        Progress = s.Duration > TimeSpan.Zero ? position.TotalSeconds / s.Duration.TotalSeconds : 0;
    }
}
```

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter NowPlayingWidgetViewModelTests`
Expected: Passed (all existing + 4 new tests).

- [ ] **Step 5: Commit**

```powershell
git add src/Isla/Widgets/NowPlaying/NowPlayingWidgetViewModel.cs tests/Isla.Tests/NowPlayingWidgetViewModelTests.cs
git commit -m "feat: add visualizer gating and album accent brush to NowPlayingWidgetViewModel"
```

---

### Task 5: `NowPlayingCollapsedView` Layout and ~30fps Beat Bars

**Files:**
- Modify: `src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml`
- Modify: `src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml.cs`
- Test: `tests/Isla.Tests/XamlHygieneTests.cs`

- [ ] **Step 1: Add failing XAML structure test to `XamlHygieneTests.cs`**

Append to `tests/Isla.Tests/XamlHygieneTests.cs`:

```csharp
    [Fact]
    public void NowPlayingCollapsedView_defines_four_beat_bars_with_foreground_fallback()
    {
        var path = Path.Combine(SourceRoot(), "Widgets", "NowPlaying", "NowPlayingCollapsedView.xaml");
        var text = File.ReadAllText(path, Encoding.UTF8);

        Assert.Contains("x:Name=\"Bar0\"", text);
        Assert.Contains("x:Name=\"Bar1\"", text);
        Assert.Contains("x:Name=\"Bar2\"", text);
        Assert.Contains("x:Name=\"Bar3\"", text);
        Assert.Contains("AccentBrush", text);
        Assert.Contains("{DynamicResource IslaForeground}", text);
    }
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter XamlHygieneTests`
Expected: FAIL (`NowPlayingCollapsedView_defines_four_beat_bars_with_foreground_fallback` fails because `Bar0` is not present).

- [ ] **Step 3: Update `NowPlayingCollapsedView.xaml` and `NowPlayingCollapsedView.xaml.cs`**

Replace `src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml`:

```xml
<UserControl x:Class="Isla.Widgets.NowPlaying.NowPlayingCollapsedView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <UserControl.Resources>
        <Style x:Key="BeatBarStyle" TargetType="Border">
            <Setter Property="Width" Value="2.5" />
            <Setter Property="Height" Value="3" />
            <Setter Property="CornerRadius" Value="1.25" />
            <Setter Property="VerticalAlignment" Value="Center" />
            <Setter Property="Background" Value="{Binding AccentBrush}" />
            <Style.Triggers>
                <DataTrigger Binding="{Binding AccentBrush}" Value="{x:Null}">
                    <Setter Property="Background" Value="{DynamicResource IslaForeground}" />
                </DataTrigger>
            </Style.Triggers>
        </Style>
    </UserControl.Resources>

    <!-- [20x20 Art]  Title — Artist…  [||||] inside the 200x36 collapsed pill. -->
    <Grid VerticalAlignment="Center">
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="Auto" />
            <ColumnDefinition Width="*" />
            <ColumnDefinition Width="Auto" />
        </Grid.ColumnDefinitions>

        <Border Grid.Column="0" Width="20" Height="20" CornerRadius="5" Margin="0,0,8,0"
                Background="{DynamicResource IslaSubtle}" VerticalAlignment="Center">
            <Border.Clip>
                <RectangleGeometry Rect="0,0,20,20" RadiusX="5" RadiusY="5" />
            </Border.Clip>
            <Grid>
                <TextBlock Text="&#xE8D6;" FontFamily="Segoe MDL2 Assets" FontSize="10"
                           Foreground="{DynamicResource IslaForeground}" Opacity="0.5"
                           HorizontalAlignment="Center" VerticalAlignment="Center" />
                <Image Source="{Binding Art}" Stretch="UniformToFill" />
            </Grid>
        </Border>

        <TextBlock Grid.Column="1" Text="{Binding CollapsedText}"
                   FontSize="12" FontWeight="SemiBold" Foreground="{DynamicResource IslaForeground}"
                   TextTrimming="CharacterEllipsis" VerticalAlignment="Center" />

        <StackPanel Grid.Column="2" Orientation="Horizontal"
                    Width="16" Height="14" Margin="8,0,0,0"
                    VerticalAlignment="Center" IsHitTestVisible="False">
            <Border x:Name="Bar0" Style="{StaticResource BeatBarStyle}" />
            <Border x:Name="Bar1" Style="{StaticResource BeatBarStyle}" Margin="2,0,0,0" />
            <Border x:Name="Bar2" Style="{StaticResource BeatBarStyle}" Margin="2,0,0,0" />
            <Border x:Name="Bar3" Style="{StaticResource BeatBarStyle}" Margin="2,0,0,0" />
        </StackPanel>
    </Grid>
</UserControl>
```

Replace `src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml.cs`:

```csharp
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Isla.Audio;

namespace Isla.Widgets.NowPlaying;

public partial class NowPlayingCollapsedView : UserControl
{
    private const double MinBarHeight = 3.0;
    private const double MaxBarHeight = 14.0;

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Border[] bars;
    private NowPlayingWidgetViewModel? subscribedVm;

    public NowPlayingCollapsedView()
    {
        InitializeComponent();
        bars = [Bar0, Bar1, Bar2, Bar3];

        timer.Tick += OnTimerTick;
        Loaded += (_, _) =>
        {
            Attach(DataContext as NowPlayingWidgetViewModel);
            SyncTimer();
        };
        Unloaded += (_, _) =>
        {
            Detach();
            StopAndReset();
        };
        IsVisibleChanged += (_, _) => SyncTimer();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded)
        {
            Attach(e.NewValue as NowPlayingWidgetViewModel);
        }

        SyncTimer();
    }

    private void Attach(NowPlayingWidgetViewModel? next)
    {
        if (ReferenceEquals(subscribedVm, next))
        {
            return;
        }

        Detach();
        if (next is not null)
        {
            subscribedVm = next;
            subscribedVm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void Detach()
    {
        if (subscribedVm is not null)
        {
            subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            subscribedVm = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NowPlayingWidgetViewModel.IsVisualizerActive))
        {
            SyncTimer();
        }
    }

    private void SyncTimer()
    {
        if (IsLoaded && IsVisible && subscribedVm is { IsVisualizerActive: true })
        {
            if (!timer.IsEnabled)
            {
                timer.Start();
            }
            return;
        }

        StopAndReset();
    }

    private void StopAndReset()
    {
        timer.Stop();
        for (var i = 0; i < bars.Length; i++)
        {
            bars[i].Height = MinBarHeight;
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (subscribedVm is not { IsVisualizerActive: true })
        {
            StopAndReset();
            return;
        }

        Span<float> bands = stackalloc float[IAudioSpectrumSource.BandCount];
        subscribedVm.ReadSpectrumBands(bands);

        var span = MaxBarHeight - MinBarHeight;
        for (var i = 0; i < bars.Length; i++)
        {
            bars[i].Height = MinBarHeight + Math.Clamp(bands[i], 0f, 1f) * span;
        }
    }
}
```

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test E:\antigravity\isla\Isla.slnx --filter XamlHygieneTests`
Expected: Passed (all tests pass, no mojibake, no resource errors).

- [ ] **Step 5: Commit**

```powershell
git add src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml.cs tests/Isla.Tests/XamlHygieneTests.cs
git commit -m "feat: add 4-bar audio visualizer UI to NowPlayingCollapsedView"
```

---

### Task 6: Wire `WasapiSpectrumSource` and Zero-Idle Lifecycle in `App.xaml.cs`

**Files:**
- Modify: `src/Isla/App.xaml.cs`

- [ ] **Step 1: Update `src/Isla/App.xaml.cs` fields, startup wiring, `ApplySettings`, full-screen watcher, and `OnExit`**

Make these exact edits in `src/Isla/App.xaml.cs`:

1. Add private fields alongside `mediaSource` / `soundPlayer`:
```csharp
    private NowPlayingWidgetViewModel? media;
    private WasapiSpectrumSource? spectrumSource;
```

2. In `OnStartup`:
   - Instantiate `spectrumSource = new WasapiSpectrumSource(errorLog);` and construct `media`:
     ```csharp
     spectrumSource = new WasapiSpectrumSource(errorLog);
     media = new NowPlayingWidgetViewModel(mediaSource, new SystemClock(), BytesToImage, spectrumSource);
     media.PropertyChanged += (_, args) =>
     {
         if (args.PropertyName == nameof(NowPlayingWidgetViewModel.IsPlaying))
         {
             SyncMediaVisualizer();
         }
     };
     ```
   - Update `audioMixer.DefaultDeviceChanged`:
     ```csharp
     audioMixer.DefaultDeviceChanged += (_, _) =>
     {
         soundPlayer.Restart(); // noise follows your headphones
         spectrumSource?.Restart();
     };
     ```
   - Update `island.StateChanged` and `island.PropertyChanged`:
     ```csharp
     island.StateChanged += (_, _) =>
     {
         SyncGeneralExpanded();
         SyncMediaVisualizer();
     };
     island.PropertyChanged += (_, args) =>
     {
         if (args.PropertyName == nameof(IslandViewModel.SelectedWidget))
         {
             SyncGeneralExpanded();
         }
         else if (args.PropertyName == nameof(IslandViewModel.CollapsedWidget))
         {
             SyncMediaVisualizer();
         }
     };
     ```
   - Call `SyncMediaVisualizer();` right after `window.Show();`.

3. In `ApplySettings`:
   - After `ThemeColors.Apply(Resources, background, text);`:
     ```csharp
     media?.SetPillBackground(background);
     ```
   - After updating visible widgets inside `if (window is not null && island is not null && clock is not null)`:
     ```csharp
     SyncMediaVisualizer();
     ```

4. Add `SyncMediaVisualizer()` right below `SyncGeneralExpanded()`:
```csharp
    private void SyncMediaVisualizer()
    {
        if (media is null)
        {
            return;
        }

        var shouldVisualize =
            island is not null
            && island.State == IslandState.Collapsed
            && ReferenceEquals(island.CollapsedWidget, media)
            && media.IsPlaying
            && !hiddenForFullScreen
            && SystemParameters.ClientAreaAnimation;

        media.SetVisualizerActive(shouldVisualize);
    }
```

5. In `StartFullScreenWatcher()`, call `SyncMediaVisualizer();` inside both the `if (fullScreen && !hiddenForFullScreen)` and `else if (!fullScreen && hiddenForFullScreen)` branches.

6. In `OnExit`:
```csharp
        media?.SetVisualizerActive(false);
        spectrumSource?.Dispose();
```

- [ ] **Step 2: Run full test suite and Release build to verify everything passes with zero warnings/errors**

Run:
```powershell
dotnet test E:\antigravity\isla\Isla.slnx -c Release
```
Expected: All unit tests pass, 0 failures, 0 warnings, 0 errors, and updated `Isla.exe` built in `src/Isla/bin/Release/net10.0-windows10.0.19041.0/Isla.exe`.

- [ ] **Step 3: Commit**

```powershell
git add src/Isla/App.xaml.cs
git commit -m "feat: wire WASAPI beat visualizer lifecycle into App"
```
