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
/// mid-call. Errors are logged and we fall back to "nothing playing".
/// </para>
/// </summary>
public sealed class WindowsMediaSource : IMediaSource, IDisposable
{
    private const int MaxThumbnailBytes = 2 * 1024 * 1024;

    private readonly GlobalSystemMediaTransportControlsSessionManager? manager;
    private readonly SynchronizationContext? uiContext;
    private readonly ErrorLog log;

    private GlobalSystemMediaTransportControlsSession? session;
    private int refreshVersion; // only the newest refresh may publish its result
    private (string Title, string Artist) lastTrack;
    private byte[]? lastThumbnail;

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
            manager.CurrentSessionChanged += source.OnCurrentSessionChanged;
            source.AttachTo(source.SafeGetCurrentSession());
            await source.RefreshAsync();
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
            manager.CurrentSessionChanged -= OnCurrentSessionChanged;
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

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachTo(SafeGetCurrentSession());
        _ = RefreshAsync(); // "_ =" : fire and forget on purpose; RefreshAsync never throws
    }

    /// <summary>Moves our event subscriptions from the old session to the new one.</summary>
    private void AttachTo(GlobalSystemMediaTransportControlsSession? next)
    {
        var old = session;
        if (old is not null)
        {
            try
            {
                old.MediaPropertiesChanged -= OnSessionChanged;
                old.PlaybackInfoChanged -= OnSessionChanged;
                old.TimelinePropertiesChanged -= OnSessionChanged;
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
                next.MediaPropertiesChanged += OnSessionChanged;
                next.PlaybackInfoChanged += OnSessionChanged;
                next.TimelinePropertiesChanged += OnSessionChanged;
            }
            catch (Exception ex)
            {
                log.Append(ex);
            }
        }
    }

    // One handler for three event types: each just means "re-read everything".
    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args) => _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        var version = Interlocked.Increment(ref refreshVersion);
        var snapshot = await ReadSnapshotAsync(session);
        Publish(version, snapshot);
    }

    private async Task<MediaSnapshot> ReadSnapshotAsync(GlobalSystemMediaTransportControlsSession? s)
    {
        if (s is null)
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

            // Album art is only re-read when the track changes (it's the slow part).
            byte[]? thumbnail = lastThumbnail;
            if ((title, artist) != lastTrack)
            {
                thumbnail = await ReadThumbnailAsync(props?.Thumbnail);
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
                Thumbnail: thumbnail);
        }
        catch (Exception ex)
        {
            log.Append(ex);
            return MediaSnapshot.None;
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
            lastTrack = (snapshot.Title, snapshot.Artist);
            lastThumbnail = snapshot.Thumbnail;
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
