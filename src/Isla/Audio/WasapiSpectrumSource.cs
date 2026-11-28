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
