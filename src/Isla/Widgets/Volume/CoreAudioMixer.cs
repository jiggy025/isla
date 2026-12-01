using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Isla.Widgets.Volume;

/// <summary>
/// Adapter over Windows' Core Audio API (through NAudio): the default output
/// device's master volume, and one "session" per app making sound.
/// <para>
/// Follows the default device: when you plug in headphones or switch output,
/// Windows calls <see cref="IMMNotificationClient.OnDefaultDeviceChanged"/> and
/// we rebind to the new device.
/// </para>
/// <para>
/// Core Audio talks to us on background threads; everything is posted to the
/// UI thread's SynchronizationContext (captured at creation). Every call is
/// guarded and logged: with no audio device, master is 0 and the list is empty.
/// </para>
/// </summary>
public sealed class CoreAudioMixer : IAudioMixer, IDisposable
{
    private readonly ErrorLog log;
    private readonly SynchronizationContext? ui;
    private readonly MMDeviceEnumerator? enumerator;
    private readonly DeviceListener? listener;
    private MMDevice? device;

    public CoreAudioMixer(ErrorLog log)
    {
        this.log = log;
        ui = SynchronizationContext.Current;
        try
        {
            enumerator = new MMDeviceEnumerator();
            listener = new DeviceListener(this);
            enumerator.RegisterEndpointNotificationCallback(listener);
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
        Bind();
    }

    /// <summary>
    /// Isla's "event context" id. Every volume change Isla makes carries it, and
    /// Windows hands it back in the notification, so our own echoes are recognised.
    /// </summary>
    private static readonly Guid IslaContext = new("5f1c0a52-7b1e-4a7e-9d3c-1a5a1e1a0001");

    public event EventHandler<MasterChangedEventArgs>? MasterChanged;
    public event EventHandler? AppsChanged;

    /// <summary>The default output device changed (e.g. headphones plugged in).</summary>
    public event EventHandler? DefaultDeviceChanged;

    public float MasterVolume => Guard(() => device?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0f, 0f);

    public bool MasterMuted => Guard(() => device?.AudioEndpointVolume.Mute ?? false, false);

    public void SetMasterVolume(float volume) =>
        Guard(() => { if (device is not null) device.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(volume, 0f, 1f); });

    public void SetMasterMuted(bool muted) =>
        Guard(() => { if (device is not null) device.AudioEndpointVolume.Mute = muted; });

    public IReadOnlyList<AppAudio> GetApps() => Guard(() =>
    {
        var result = new List<AppAudio>();
        ForEachSession(session =>
        {
            var id = session.GetSessionInstanceIdentifier;
            var (name, iconPath) = Describe(session);
            result.Add(new AppAudio(id, name, iconPath, session.SimpleAudioVolume.Volume, session.SimpleAudioVolume.Mute));
            return false; // keep going
        });
        return (IReadOnlyList<AppAudio>)result;
    }, []);

    public void SetAppVolume(string id, float volume) => WithSession(id, s => s.SimpleAudioVolume.Volume = Math.Clamp(volume, 0f, 1f));

    public void SetAppMuted(string id, bool muted) => WithSession(id, s => s.SimpleAudioVolume.Mute = muted);

    public void Dispose()
    {
        Unbind();
        Guard(() =>
        {
            if (listener is not null)
            {
                enumerator?.UnregisterEndpointNotificationCallback(listener);
            }
            enumerator?.Dispose();
        });
    }

    /// <summary>Attach to the current default output device.</summary>
    private void Bind()
    {
        Unbind();
        Guard(() =>
        {
            if (enumerator is null || !enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
            {
                return;
            }
            device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            device.AudioEndpointVolume.NotificationGuid = IslaContext; // our changes carry this id
            device.AudioEndpointVolume.OnVolumeNotification += OnVolumeNotification;
            device.AudioSessionManager.OnSessionCreated += OnSessionCreated;
        });
    }

    private void Unbind()
    {
        var old = device;
        device = null;
        if (old is null)
        {
            return;
        }
        Guard(() =>
        {
            old.AudioEndpointVolume.OnVolumeNotification -= OnVolumeNotification;
            old.AudioSessionManager.OnSessionCreated -= OnSessionCreated;
            old.Dispose();
        });
    }

    private void OnVolumeNotification(AudioVolumeNotificationData data)
    {
        var fromIsla = data.EventContext == IslaContext;
        Post(() => MasterChanged?.Invoke(this, new MasterChangedEventArgs(fromIsla)));
    }

    private void OnSessionCreated(object sender, IAudioSessionControl newSession) => Post(() => AppsChanged?.Invoke(this, EventArgs.Empty));

    private void OnDefaultDeviceChanged() => Post(() =>
    {
        Bind();
        // Not from Isla: the island peeks with the new device's volume.
        MasterChanged?.Invoke(this, new MasterChangedEventArgs(FromIsla: false));
        AppsChanged?.Invoke(this, EventArgs.Empty);
        DefaultDeviceChanged?.Invoke(this, EventArgs.Empty);
    });

    private void WithSession(string id, Action<AudioSessionControl> action) => Guard(() =>
        ForEachSession(session =>
        {
            if (session.GetSessionInstanceIdentifier != id)
            {
                return false;
            }
            action(session);
            return true; // found: stop
        }));

    /// <summary>Visits live sessions; <paramref name="visit"/> returns true to stop early.</summary>
    private void ForEachSession(Func<AudioSessionControl, bool> visit)
    {
        if (device is null)
        {
            return;
        }
        var manager = device.AudioSessionManager;
        manager.RefreshSessions();
        var sessions = manager.Sessions;
        for (var i = 0; i < sessions.Count; i++)
        {
            using var session = sessions[i]; // COM wrapper: release it promptly
            if (session.State == AudioSessionState.AudioSessionStateExpired)
            {
                continue;
            }
            if (visit(session))
            {
                return;
            }
        }
    }

    private static (string Name, string? IconPath) Describe(AudioSessionControl session)
    {
        if (session.IsSystemSoundsSession)
        {
            return ("System sounds", null);
        }

        string? exe = null;
        string? processName = null;
        var displayName = session.DisplayName;
        try
        {
            using var process = Process.GetProcessById((int)session.GetProcessID);
            processName = process.ProcessName;
            exe = process.MainModule?.FileName; // can be denied for elevated apps
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Process gone or not accessible: keep what we have.
        }

        var fileDescription = string.IsNullOrWhiteSpace(displayName) || displayName.StartsWith('@')
            ? TryReadFileDescription(exe)
            : null;
        return (ResolveAppName(displayName, fileDescription, processName), exe);
    }

    public static string ResolveAppName(string? displayName, string? fileDescription, string? processName)
    {
        if (!string.IsNullOrWhiteSpace(displayName) && !displayName.StartsWith('@'))
        {
            return displayName.Trim();
        }

        // "@%SystemRoot%\..." style names are resource ids, not readable names.
        if (!string.IsNullOrWhiteSpace(fileDescription))
        {
            return fileDescription.Trim();
        }

        if (!string.IsNullOrWhiteSpace(processName))
        {
            return char.ToUpperInvariant(processName[0]) + processName[1..];
        }

        return "App";
    }

    private static string? TryReadFileDescription(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        try
        {
            return FileVersionInfo.GetVersionInfo(exePath).FileDescription;
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or ArgumentException or IOException)
        {
            return null;
        }
    }

    private void Post(Action action)
    {
        void Run()
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                log.Append(ex);
            }
        }

        if (ui is null)
        {
            Run();
        }
        else
        {
            ui.Post(_ => Run(), null);
        }
    }

    private T Guard<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            log.Append(ex);
            return fallback;
        }
    }

    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
    }

    /// <summary>Windows calls this COM callback when audio devices change.</summary>
    private sealed class DeviceListener(CoreAudioMixer owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia)
            {
                owner.OnDefaultDeviceChanged();
            }
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
