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
    private readonly SynchronizationContext? ui;
    private WasapiOut? output;
    private NoiseKind wanted = NoiseKind.Off; // what the timer asked for
    private int restartsInARow;               // stops endless restarts if the device keeps failing

    public NAudioSoundPlayer(ErrorLog log)
    {
        this.log = log;
        ui = SynchronizationContext.Current;
    }

    /// <summary>
    /// Re-opens the noise on the CURRENT default device. WASAPI output is tied to
    /// the device it was opened on, so App calls this when the default output
    /// changes (e.g. headphones plugged in).
    /// </summary>
    public void Restart()
    {
        if (wanted != NoiseKind.Off)
        {
            SetNoise(wanted);
        }
    }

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
        if (kind != wanted)
        {
            restartsInARow = 0;
        }
        wanted = kind;
        Stop();
        if (kind == NoiseKind.Off)
        {
            return;
        }

        try
        {
            var created = new WasapiOut(AudioClientShareMode.Shared, latency: 200);
            created.PlaybackStopped += OnPlaybackStopped;
            created.Init(new NoiseProvider(new NoiseGenerator(kind, Environment.TickCount), NoiseVolume));
            created.Play();
            output = created;
        }
        catch (Exception ex)
        {
            log.Append(ex);
            Stop();
        }
    }

    public void Dispose()
    {
        wanted = NoiseKind.Off;
        Stop();
    }

    /// <summary>
    /// WASAPI stops with an error when its device disappears (unplugged, or some
    /// Bluetooth/USB devices after sleep). If noise is still wanted, reopen it
    /// on whatever the default device is now — at most 3 times in a row.
    /// </summary>
    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null || !ReferenceEquals(sender, output))
        {
            return; // a normal Stop(), or an old output we already replaced
        }
        log.Append(e.Exception);
        if (wanted == NoiseKind.Off || restartsInARow >= 3)
        {
            return;
        }
        restartsInARow++;

        // Not from inside NAudio's own callback: post it.
        void RestartLater() => Restart();
        if (ui is null)
        {
            RestartLater();
        }
        else
        {
            ui.Post(_ => RestartLater(), null);
        }
    }

    private void Stop()
    {
        var old = output;
        output = null; // before Stop(): its PlaybackStopped must see it as "old"
        try
        {
            if (old is not null)
            {
                old.PlaybackStopped -= OnPlaybackStopped;
                old.Stop();
                old.Dispose();
            }
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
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
