namespace Isla.Audio;

/// <summary>Background noise colours for focus sessions.</summary>
public enum NoiseKind
{
    Off,
    White,
    Pink,
    Brown,
}

/// <summary>
/// Everything Isla plays through the speakers. An interface so the timer's
/// logic can be tested without sound (tests record calls instead).
/// </summary>
public interface ISoundPlayer
{
    /// <summary>A short "attention" sound, e.g. when a timer ends.</summary>
    void PlayChime();

    /// <summary>Starts looping the given noise, or stops it with <see cref="NoiseKind.Off"/>.</summary>
    void SetNoise(NoiseKind kind);
}
