using System.Media;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Isla.Audio;

/// <summary>
/// Real speakers: loops noise through WASAPI (Windows' modern audio path) and
/// plays the system "Asterisk" sound as the chime. Never throws: with no audio
/// device, Isla just stays silent and logs why.
/// </summary>
public sealed class NAudioSoundPlayer : ISoundPlayer, IDisposable
{
    private const float NoiseVolume = 0.25f;

    private readonly ErrorLog log;
    private WasapiOut? output;

    public NAudioSoundPlayer(ErrorLog log) => this.log = log;

    public void PlayChime()
    {
        try
        {
            SystemSounds.Asterisk.Play();
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
    }

    public void SetNoise(NoiseKind kind)
    {
        Stop();
        if (kind == NoiseKind.Off)
        {
            return;
        }

        try
        {
            output = new WasapiOut(AudioClientShareMode.Shared, latency: 200);
            output.Init(new NoiseProvider(new NoiseGenerator(kind, Environment.TickCount), NoiseVolume));
            output.Play();
        }
        catch (Exception ex)
        {
            log.Append(ex);
            Stop();
        }
    }

    public void Dispose() => Stop();

    private void Stop()
    {
        try
        {
            output?.Stop();
            output?.Dispose();
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
        output = null;
    }

    /// <summary>
    /// NAudio pulls audio from an ISampleProvider: whenever the sound card needs
    /// more, it calls Read and we fill the buffer. 48 kHz stereo float matches
    /// most Windows mixers, so no resampling is needed. Fades in over 300 ms so
    /// starting doesn't "pop".
    /// </summary>
    private sealed class NoiseProvider(NoiseGenerator generator, float volume) : ISampleProvider
    {
        private const int SampleRate = 48_000;
        private const int FadeSamples = SampleRate * 3 / 10;
        private int produced;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            for (var i = 0; i < count; i += 2)
            {
                var fade = produced < FadeSamples ? (float)produced / FadeSamples : 1f;
                var sample = generator.Next() * volume * fade;
                buffer[offset + i] = sample;          // left
                if (i + 1 < count)
                {
                    buffer[offset + i + 1] = sample;  // right
                }
                produced++;
            }
            return count; // never ends: it loops until stopped
        }
    }
}
