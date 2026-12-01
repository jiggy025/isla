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

    // Several apps can have media at once. We listen to play/pause on every one of them
    // (to notice another app starting) and let the chooser decide which one we show.
    private readonly MediaSessionChooser chooser = new();
    private readonly HashSet<GlobalSystemMediaTransportControlsSession> watched = [];   // every session, not every app
    private readonly Dictionary<GlobalSystemMediaTransportControlsSession, bool> lastKnownPlaying = [];
    private IReadOnlyList<MediaPlayerInfo> latestPlayers = []; // written under sessionLock
    private int refreshVersion; // only the newest refresh may publish / cache its result

    // Album art cached together with the track it belongs to: one immutable
    // object swapped as a whole, so a reader can never see track A with art B.
    private sealed record CachedArt(string AppId, string Title, string Artist, byte[]? Bytes);
    private CachedArt? cachedArt;

    private WindowsMediaSource(GlobalSystemMediaTransportControlsSessionManager? manager, SynchronizationContext? uiContext, ErrorLog log)
    {
        this.manager = manager;
        this.uiContext = uiContext;
        this.log = log;
    }

    public MediaSnapshot Current { get; private set; } = MediaSnapshot.None;

    public IReadOnlyList<MediaPlayerInfo> Players { get; private set; } = [];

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
            source.Recheck();

            // The first snapshot is set directly (we're back on the UI thread after
            // the await), so the widget starts from the real state and doesn't
            // mistake "already playing at startup" for a new track.
            source.Current = await source.ReadSnapshotAsync(source.session, readArt: true) ?? MediaSnapshot.None;
            source.Players = source.latestPlayers;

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

    /// <summary>The user picked this app in the switcher: show it until it closes or another app starts playing.</summary>
    public void Select(string appId)
    {
        // Off the UI thread: Recheck makes cross-process Windows calls and may wait for the lock.
        _ = Task.Run(() =>
        {
            lock (sessionLock)
            {
                chooser.Pin(appId);
            }
            Recheck();
            return RefreshAsync(readArt: true);
        });
    }

    public void Dispose()
    {
        if (manager is not null)
        {
            manager.CurrentSessionChanged -= OnSessionsChanged;
            manager.SessionsChanged -= OnSessionsChanged;
        }
        lock (sessionLock)
        {
            foreach (var s in watched)
            {
                try { s.PlaybackInfoChanged -= OnAnyPlaybackChanged; } catch (Exception) { }
            }
            watched.Clear();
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
    // Event handlers hand the work to the thread pool and return at once: Recheck takes our
    // lock and calls back into Windows' media service, and an event thread waiting on our lock
    // while we wait on Windows could deadlock.
    private void OnSessionsChanged<TArgs>(GlobalSystemMediaTransportControlsSessionManager sender, TArgs args) =>
        _ = Task.Run(() =>
        {
            Recheck();
            return RefreshAsync(readArt: true); // "_ =" : fire and forget on purpose; never throws
        });

    // Any session played or paused: maybe another app should be shown now.
    private void OnAnyPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        _ = Task.Run(() =>
        {
            var switched = Recheck();
            return RefreshAsync(readArt: switched); // a different app: read its art; same app: reuse it
        });

    /// <summary>
    /// Re-syncs the play/pause listeners with Windows' list of sessions, asks the chooser
    /// which app to show and attaches to it. Returns true when the shown app changed.
    /// </summary>
    private bool Recheck()
    {
        if (manager is null)
        {
            return false;
        }

        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
        try
        {
            sessions = manager.GetSessions();
        }
        catch (Exception ex)
        {
            log.Append(ex);
            return false;
        }

        var windowsCurrent = SafeGetCurrentSession();

        lock (sessionLock)
        {
            // Every session with an id (an app can have several, e.g. one per Edge tab).
            var all = new List<(string Id, GlobalSystemMediaTransportControlsSession Session, bool IsPlaying)>();
            foreach (var s in sessions)
            {
                var id = SafeId(s);
                if (id.Length > 0)
                {
                    all.Add((id, s, IsPlayingSafe(s)));
                }
            }

            // Listen to play/pause on every session (keyed by the session itself, not its app id).
            foreach (var old in watched.ToList())
            {
                if (!all.Exists(a => ReferenceEquals(a.Session, old)))
                {
                    try { old.PlaybackInfoChanged -= OnAnyPlaybackChanged; } catch (Exception) { }
                    watched.Remove(old);
                    lastKnownPlaying.Remove(old);
                }
            }
            foreach (var a in all)
            {
                if (!watched.Contains(a.Session))
                {
                    try
                    {
                        a.Session.PlaybackInfoChanged += OnAnyPlaybackChanged;
                        watched.Add(a.Session);
                    }
                    catch (Exception ex)
                    {
                        log.Append(ex);
                    }
                }
            }

            // One session per app, in Windows' order: its current one, else a playing one, else the first.
            var picks = MediaSessionChooser.PickPerApp(
                all.Select(a => (a.Id, a.IsPlaying, ReferenceEquals(a.Session, windowsCurrent))).ToList());
            var present = picks.Select(i => all[i]).ToList();

            var states = present.Select(p => new MediaSessionState(p.Id, p.IsPlaying)).ToList();
            var chosenId = chooser.Choose(states, SafeId(windowsCurrent));
            latestPlayers = states.Select(st => new MediaPlayerInfo(st.AppId, AppNames.FromAppId(st.AppId), st.IsPlaying)).ToList();

            var next = present.FirstOrDefault(p => p.Id == chosenId).Session;
            var switched = !ReferenceEquals(session, next);
            AttachTo(next); // re-entering sessionLock on the same thread is allowed
            if (switched)
            {
                cachedArt = null; // never show the previous app's art with the new title
            }
            return switched;
        }
    }

    private static string SafeId(GlobalSystemMediaTransportControlsSession? s)
    {
        try
        {
            return s?.SourceAppUserModelId ?? "";
        }
        catch (Exception)
        {
            return ""; // the app closed mid-call
        }
    }

    /// <summary>
    /// "Changing" (browsers between videos or during an ad switch) counts as playing, so the
    /// shown app doesn't jump away and back every time a new video loads.
    /// </summary>
    public static bool CountsAsPlaying(GlobalSystemMediaTransportControlsSessionPlaybackStatus status) =>
        status is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
            or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing;

    // Call under sessionLock. A failed read keeps the last known state: guessing "paused" would
    // look like the app just started playing on the next successful read.
    private bool IsPlayingSafe(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            var playing = s.GetPlaybackInfo() is { } info && CountsAsPlaying(info.PlaybackStatus);
            lastKnownPlaying[s] = playing;
            return playing;
        }
        catch (Exception)
        {
            return lastKnownPlaying.GetValueOrDefault(s);
        }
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
        IReadOnlyList<MediaPlayerInfo> players;
        lock (sessionLock)
        {
            players = latestPlayers;
        }
        var snapshot = await ReadSnapshotAsync(session, readArt, version);
        if (snapshot is not null) // null = transient error: keep showing what we had
        {
            Publish(version, snapshot, players);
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
            var appId = SafeId(s);
            if (!readArt && cached is not null && cached.AppId == appId && cached.Title == title && cached.Artist == artist)
            {
                thumbnail = cached.Bytes;
            }
            else
            {
                thumbnail = await ReadThumbnailAsync(props?.Thumbnail);
                if (version == 0 || version == Volatile.Read(ref refreshVersion))
                {
                    cachedArt = new CachedArt(appId, title, artist, thumbnail); // newest read only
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

    private void Publish(int version, MediaSnapshot snapshot, IReadOnlyList<MediaPlayerInfo> players)
    {
        void Apply()
        {
            if (version != Volatile.Read(ref refreshVersion))
            {
                return; // a newer refresh started meanwhile; its result wins
            }
            Current = snapshot;
            Players = players;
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
