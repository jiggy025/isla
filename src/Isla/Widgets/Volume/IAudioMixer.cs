namespace Isla.Widgets.Volume;

/// <summary>One app's audio session (e.g. Spotify), as Windows' mixer shows it.</summary>
/// <param name="Id">Windows' session id; stable while the app runs.</param>
/// <param name="IconPath">The app's exe, for its icon; null when unknown.</param>
public sealed record AppAudio(string Id, string Name, string? IconPath, float Volume, bool Muted);

/// <param name="FromIsla">True when Isla's own slider caused the change. Windows
/// tags every change with an "event context" id; Isla sets its own, so it can
/// recognise its echoes reliably (even late ones, mid-drag).</param>
public sealed record MasterChangedEventArgs(bool FromIsla);

/// <summary>
/// Windows' volume controls, as Isla needs them. Volumes are 0..1.
/// Events are raised on the UI thread.
/// </summary>
public interface IAudioMixer
{
    float MasterVolume { get; }
    bool MasterMuted { get; }
    void SetMasterVolume(float volume);
    void SetMasterMuted(bool muted);

    IReadOnlyList<AppAudio> GetApps();
    void SetAppVolume(string id, float volume);
    void SetAppMuted(string id, bool muted);

    /// <summary>Master volume/mute changed (by anyone, including Isla).</summary>
    event EventHandler<MasterChangedEventArgs>? MasterChanged;

    /// <summary>An app started or stopped making sound, or the output device changed.</summary>
    event EventHandler? AppsChanged;
}
