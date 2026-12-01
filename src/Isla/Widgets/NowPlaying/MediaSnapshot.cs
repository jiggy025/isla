namespace Isla.Widgets.NowPlaying;

/// <summary>
/// Everything known about what's playing, at one moment. Immutable, so it can
/// be handed between threads safely and compared easily in tests.
/// </summary>
/// <param name="PositionUpdatedAt">When <paramref name="Position"/> was measured.
/// Apps report position only now and then; we add the elapsed time ourselves.</param>
/// <param name="Thumbnail">Album art as encoded image bytes (PNG/JPEG), or null.</param>
/// <param name="AppId">The id Windows reports for the playing app (e.g. "MSEdge", "Spotify.exe"),
/// used to look up its proper name and icon.</param>
public sealed record MediaSnapshot(
    bool HasSession,
    string Title,
    string Artist,
    string AppName,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset PositionUpdatedAt,
    bool CanPlayPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek,
    byte[]? Thumbnail,
    string AppId = "")
{
    /// <summary>No media app is reporting anything.</summary>
    public static MediaSnapshot None { get; } = new(
        false, "", "", "", false, TimeSpan.Zero, TimeSpan.Zero, DateTimeOffset.MinValue,
        false, false, false, false, null);
}

/// <summary>
/// Where Now Playing gets its data and sends its button presses. The real one
/// wraps Windows' media API; tests use a fake.
/// </summary>
public interface IMediaSource
{
    MediaSnapshot Current { get; }

    /// <summary>Every app that currently has media (for the switcher), in Windows' order.</summary>
    IReadOnlyList<MediaPlayerInfo> Players { get; }

    /// <summary>Show and control this app (the user picked it in the switcher).</summary>
    void Select(string appId);

    /// <summary>Raised (on the UI thread) whenever <see cref="Current"/> changes.</summary>
    event EventHandler? Changed;

    Task PlayPauseAsync();
    Task NextAsync();
    Task PreviousAsync();
    Task SeekAsync(TimeSpan position);
}

/// <summary>One media app for the switcher: its id, short name and whether it's playing.</summary>
public sealed record MediaPlayerInfo(string AppId, string AppName, bool IsPlaying);
