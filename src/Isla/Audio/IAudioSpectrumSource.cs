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
