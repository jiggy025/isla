using Windows.Media.Control;

namespace Isla.Widgets.NowPlaying;

/// <summary>
/// Adapter over Windows' "Global System Media Transport Controls" (GSMTC): the
/// same API the volume flyout uses to show what's playing in Spotify, browsers,
/// VLC, etc. It turns that API into our simple <see cref="IMediaSource"/>.
/// <para>
/// Threading: GSMTC raises events on background threads. We do the async reads
/// there, then <c>Post</c> the result to the UI thread's SynchronizationContext
/// (captured when created), so <see cref="Changed"/> always fires on the UI thread.
/// </para>
/// <para>
/// Every WinRT call is guarded: GSMTC throws COM exceptions when an app closes
/// mid-call. A one-off error keeps the last good snapshot; only a session that
/// is really gone becomes "nothing playing".
/// </para>
/// </summary>
public sealed class WindowsMediaSource : IMediaSource, IDisposable
{
    private const int MaxThumbnailBytes = 2 * 1024 * 1024;

    private readonly GlobalSystemMediaTransportControlsSessionManager? manager;
    private readonly SynchronizationContext? uiContext;
    private readonly ErrorLog log;
    private readonly object sessionLock = new(); // events can arrive on several threads at once

    private GlobalSystemMediaTransportControlsSession? session;
    private int refreshVersion; // only the newest refresh may publish / cache its result

    // Album art cached together with the track it belongs to: one immutable
    // object swapped as a whole, so a reader can never see track A with art B.
    private sealed record CachedArt(string Title, string Artist, byte[]? Bytes);
    private CachedArt? cachedArt;

    private WindowsMediaSource(GlobalSystemMediaTransportControlsSessionManager? manager, SynchronizationContext? uiContext, ErrorLog log)
    {
        this.manager = manager;
        this.uiContext = uiContext;
        this.log = log;
    }

    public MediaSnapshot Current { get; private set; } = MediaSnapshot.None;

    public event EventHandler? Changed;

    /// <summary>
    /// Call from the UI thread. Never throws: if Windows' media API is unavailable,
    /// the returned source simply stays at "nothing playing".
    /// </summary>
    public static async Task<WindowsMediaSource> CreateAsync(ErrorLog log)
    {
        var ui = SynchronizationContext.Current;
        GlobalSystemMediaTransportControlsSessionManager? manager = null;
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }

        var source = new WindowsMediaSource(manager, ui, log);
        if (manager is not null)
        {
            source.AttachTo(source.SafeGetCurrentSession());

            // The first snapshot is set directly (we're back on the UI thread after
            // the await), so the widget starts from the real state and doesn't
            // mistake "already playing at startup" for a new track.
            source.Current = await source.ReadSnapshotAsync(source.session, readArt: true) ?? MediaSnapshot.None;

            manager.CurrentSessionChanged += source.OnSessionsChanged;
            manager.SessionsChanged += source.OnSessionsChanged; // backstop: fires when an app closes
        }
        return source;
    }

    public Task PlayPauseAsync() => RunCommandAsync(s => s.TryTogglePlayPauseAsync().AsTask());

    public Task NextAsync() => RunCommandAsync(s => s.TrySkipNextAsync().AsTask());

    public Task PreviousAsync() => RunCommandAsync(s => s.TrySkipPreviousAsync().AsTask());

    public Task SeekAsync(TimeSpan position) =>
        RunCommandAsync(s => s.TryChangePlaybackPositionAsync(position.Ticks).AsTask());

    public void Dispose()
    {
        if (manager is not null)
        {
            manager.CurrentSessionChanged -= OnSessionsChanged;
            manager.SessionsChanged -= OnSessionsChanged;
        }
        AttachTo(null);
    }

    private async Task RunCommandAsync(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> command)
    {
        var s = session;
        if (s is null)
        {
            return;
        }
        try
        {
            await command(s);
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
    }

    private GlobalSystemMediaTransportControlsSession? SafeGetCurrentSession()
    {
        try
        {
            return manager?.GetCurrentSession();
        }
        catch (Exception ex)
        {
            log.Append(ex);
            return null;
        }
    }

    /// <summary>True if Windows still lists this session (it may linger briefly after the app closes).</summary>
    private bool StillExists(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            foreach (var other in manager!.GetSessions())
            {
                if (other.SourceAppUserModelId == s.SourceAppUserModelId)
                {
                    return true;
                }
            }
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Generic signature so it can serve both CurrentSessionChanged and SessionsChanged.
    private void OnSessionsChanged<TArgs>(GlobalSystemMediaTransportControlsSessionManager sender, TArgs args)
    {
        AttachTo(SafeGetCurrentSession());
        _ = RefreshAsync(readArt: true); // "_ =" : fire and forget on purpose; RefreshAsync never throws
    }

    /// <summary>Moves our event subscriptions from the old session to the new one.</summary>
    private void AttachTo(GlobalSystemMediaTransportControlsSession? next)
    {
        // A lock: two "session changed" events on two threads must not both
        // move subscriptions at once (double-subscribe, or never unsubscribe).
        lock (sessionLock)
        {
            var old = session;
            if (ReferenceEquals(old, next))
            {
                return;
            }

            if (old is not null)
            {
                try
                {
                    old.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                    old.PlaybackInfoChanged -= OnPlaybackOrTimelineChanged;
                    old.TimelinePropertiesChanged -= OnPlaybackOrTimelineChanged;
                }
                catch (Exception)
                {
                    // The old app may already be gone; nothing to unsubscribe from.
                }
            }

            session = next;
            if (next is not null)
            {
                try
                {
                    next.MediaPropertiesChanged += OnMediaPropertiesChanged;
                    next.PlaybackInfoChanged += OnPlaybackOrTimelineChanged;
                    next.TimelinePropertiesChanged += OnPlaybackOrTimelineChanged;
                }
                catch (Exception ex)
                {
                    log.Append(ex);
                }
            }
        }
    }

    // Title/artist/art changed: re-read the art too. Apps often send the art a
    // moment after the title, in a second MediaPropertiesChanged.
    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        _ = RefreshAsync(readArt: true);

    // Play/pause or position changed: reuse cached art (cheap, these fire often).
    private void OnPlaybackOrTimelineChanged<TArgs>(GlobalSystemMediaTransportControlsSession sender, TArgs args) =>
        _ = RefreshAsync(readArt: false);

    private async Task RefreshAsync(bool readArt)
    {
        var version = Interlocked.Increment(ref refreshVersion);
        var snapshot = await ReadSnapshotAsync(session, readArt, version);
        if (snapshot is not null) // null = transient error: keep showing what we had
        {
            Publish(version, snapshot);
        }
    }

    /// <returns>The snapshot, or null to keep the previous one (a one-off error on a live session).</returns>
    private async Task<MediaSnapshot?> ReadSnapshotAsync(GlobalSystemMediaTransportControlsSession? s, bool readArt, int version = 0)
    {
        if (s is null || !StillExists(s))
        {
            return MediaSnapshot.None;
        }

        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            var playback = s.GetPlaybackInfo();
            var timeline = s.GetTimelineProperties();

            var title = props?.Title ?? "";
            var artist = props?.Artist ?? "";

            // Reuse cached art only if it belongs to this same track and nothing
            // says the art changed; otherwise read it (the slow part).
            var cached = cachedArt;
            byte[]? thumbnail;
            if (!readArt && cached is not null && cached.Title == title && cached.Artist == artist)
            {
                thumbnail = cached.Bytes;
            }
            else
            {
                thumbnail = await ReadThumbnailAsync(props?.Thumbnail);
                if (version == 0 || version == Volatile.Read(ref refreshVersion))
                {
                    cachedArt = new CachedArt(title, artist, thumbnail); // newest read only
                }
            }

            var controls = playback?.Controls;
            return new MediaSnapshot(
                HasSession: true,
                Title: title,
                Artist: artist,
                AppName: AppNames.FromAppId(s.SourceAppUserModelId ?? ""),
                IsPlaying: playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Position: timeline.Position,
                Duration: timeline.EndTime - timeline.StartTime,
                PositionUpdatedAt: timeline.LastUpdatedTime,
                CanPlayPause: controls?.IsPlayPauseToggleEnabled ?? false,
                CanNext: controls?.IsNextEnabled ?? false,
                CanPrevious: controls?.IsPreviousEnabled ?? false,
                CanSeek: controls?.IsPlaybackPositionEnabled ?? false,
                Thumbnail: thumbnail,
                AppId: s.SourceAppUserModelId ?? "");
        }
        catch (Exception ex)
        {
            log.Append(ex);
            // Still listed by Windows → probably a hiccup mid track change: keep the
            // last snapshot (no flicker, no second peek). Gone → nothing playing.
            return StillExists(s) ? null : MediaSnapshot.None;
        }
    }

    private static async Task<byte[]?> ReadThumbnailAsync(Windows.Storage.Streams.IRandomAccessStreamReference? reference)
    {
        if (reference is null)
        {
            return null;
        }

        try
        {
            using var winStream = await reference.OpenReadAsync();
            if (winStream.Size is 0 or > MaxThumbnailBytes)
            {
                return null; // empty, or too big to be worth the memory
            }

            using var stream = winStream.AsStreamForRead(); // WinRT stream → .NET Stream
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            return copy.ToArray();
        }
        catch (Exception)
        {
            return null; // art is optional
        }
    }

    private void Publish(int version, MediaSnapshot snapshot)
    {
        void Apply()
        {
            if (version != Volatile.Read(ref refreshVersion))
            {
                return; // a newer refresh started meanwhile; its result wins
            }
            Current = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        if (uiContext is null)
        {
            Apply();
        }
        else
        {
            uiContext.Post(_ => Apply(), null);
        }
    }
}
