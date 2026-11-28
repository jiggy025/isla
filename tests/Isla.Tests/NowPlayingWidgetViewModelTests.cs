using System.Windows.Media;
using Isla.Widgets;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.NowPlaying;

namespace Isla.Tests;

public class NowPlayingWidgetViewModelTests
{
    // Pretends to be Spotify/YouTube: tests set snapshots and read back commands.
    private sealed class FakeMediaSource(MediaSnapshot initial) : IMediaSource
    {
        public MediaSnapshot Current { get; private set; } = initial;
        public event EventHandler? Changed;
        public List<string> Calls { get; } = [];

        public void Set(MediaSnapshot next)
        {
            Current = next;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public Task PlayPauseAsync() { Calls.Add("playpause"); return Task.CompletedTask; }
        public Task NextAsync() { Calls.Add("next"); return Task.CompletedTask; }
        public Task PreviousAsync() { Calls.Add("previous"); return Task.CompletedTask; }
        public Task SeekAsync(TimeSpan position) { Calls.Add($"seek:{position}"); return Task.CompletedTask; }
    }

    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private readonly FakeClock clock = new(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.FromHours(8)));
    private FakeMediaSource source = new(MediaSnapshot.None);

    private NowPlayingWidgetViewModel Make(MediaSnapshot snapshot)
    {
        source = new FakeMediaSource(snapshot);
        return new NowPlayingWidgetViewModel(source, clock);
    }

    private MediaSnapshot Song(string title, string artist, bool playing, double pos = 0, double dur = 180, double updatedSecondsAgo = 0) =>
        new(HasSession: true, Title: title, Artist: artist, AppName: "Spotify", IsPlaying: playing,
            Position: TimeSpan.FromSeconds(pos), Duration: TimeSpan.FromSeconds(dur),
            PositionUpdatedAt: clock.Now.AddSeconds(-updatedSecondsAgo),
            CanPlayPause: true, CanNext: true, CanPrevious: true, CanSeek: true, Thumbnail: null);

    [Fact]
    public void No_session_is_inactive_and_shows_nothing_playing()
    {
        var vm = Make(MediaSnapshot.None);

        Assert.False(vm.IsActive);
        Assert.False(vm.HasSession);
        Assert.Equal("Nothing playing", vm.TitleText);
    }

    [Fact]
    public void Playing_track_is_active_with_title_dash_artist_collapsed()
    {
        var vm = Make(Song("Blue", "Yung Kai", playing: true));

        Assert.True(vm.IsActive);
        Assert.Equal(WidgetPriority.Media, vm.Priority);
        Assert.Equal("Blue — Yung Kai", vm.CollapsedText);
    }

    [Fact]
    public void Paused_track_is_inactive_so_pill_returns_to_clock() =>
        Assert.False(Make(Song("Blue", "Yung Kai", playing: false)).IsActive);

    [Fact]
    public void Missing_artist_collapsed_text_is_title_only() =>
        Assert.Equal("Podcast 12", Make(Song("Podcast 12", "", playing: true)).CollapsedText);

    // Review fix: a browser between videos / during ads reports an empty title.
    [Fact]
    public void Empty_title_falls_back_to_app_name()
    {
        var vm = Make(Song("", "", playing: true));

        Assert.Equal("Spotify", vm.TitleText);
        Assert.Equal("Spotify", vm.CollapsedText);
    }

    [Fact]
    public void Position_is_interpolated_while_playing_and_clamped_to_duration()
    {
        var vm = Make(Song("Blue", "Yung Kai", true, pos: 60, dur: 180, updatedSecondsAgo: 30));

        Assert.Equal("1:30", vm.PositionText);
        Assert.Equal("3:00", vm.DurationText);
        Assert.Equal(0.5, vm.Progress, 3);

        clock.Now = clock.Now.AddMinutes(10);
        vm.Tick();

        Assert.Equal("3:00", vm.PositionText);
        Assert.Equal(1.0, vm.Progress, 3);
    }

    [Fact]
    public void Paused_position_is_not_interpolated() =>
        Assert.Equal("1:00", Make(Song("Blue", "Yung Kai", false, pos: 60, dur: 180, updatedSecondsAgo: 30)).PositionText);

    [Fact]
    public void Zero_duration_hides_timeline()
    {
        Assert.False(Make(Song("Live Radio", "", true, pos: 0, dur: 0)).ShowTimeline);
        Assert.True(Make(Song("Blue", "Yung Kai", true)).ShowTimeline);
    }

    [Fact]
    public void Session_disappearing_clears_track_and_deactivates()
    {
        var vm = Make(Song("Blue", "Yung Kai", true) with { Thumbnail = [1] });

        source.Set(MediaSnapshot.None);

        Assert.False(vm.IsActive);
        Assert.Equal("Nothing playing", vm.TitleText);
        Assert.Null(vm.Art);
    }

    [Fact]
    public void New_track_while_playing_requests_peek()
    {
        var vm = Make(Song("Blue", "Yung Kai", true));
        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        source.Set(Song("Lifetime", "Ben&Ben", true));

        Assert.Equal(1, peeks);
    }

    [Fact]
    public void First_snapshot_does_not_request_peek()
    {
        // Isla starting while a song already plays must not peek; nor must a repeat of it.
        var vm = Make(Song("Blue", "Yung Kai", true));
        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        source.Set(Song("Blue", "Yung Kai", true));

        Assert.Equal(0, peeks);
    }

    [Fact]
    public void Pause_resume_same_track_does_not_request_peek()
    {
        var vm = Make(Song("Blue", "Yung Kai", true));
        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        source.Set(Song("Blue", "Yung Kai", false));
        source.Set(Song("Blue", "Yung Kai", true));

        Assert.Equal(0, peeks);
    }

    [Fact]
    public void New_track_while_paused_does_not_request_peek()
    {
        var vm = Make(Song("Blue", "Yung Kai", true));
        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        source.Set(Song("Lifetime", "Ben&Ben", false));

        Assert.Equal(0, peeks);
    }

    [Fact]
    public async Task Commands_forward_to_source_and_seek_uses_fraction_of_duration()
    {
        var vm = Make(Song("Blue", "Yung Kai", true, pos: 0, dur: 200));

        await vm.PlayPauseCommand.ExecuteAsync(null);
        await vm.NextCommand.ExecuteAsync(null);
        await vm.PreviousCommand.ExecuteAsync(null);
        await vm.SeekCommand.ExecuteAsync(0.25);

        Assert.Equal(["playpause", "next", "previous", "seek:00:00:50"], source.Calls);
    }

    [Fact]
    public void Commands_disabled_when_app_does_not_support_them()
    {
        var vm = Make(Song("Blue", "Yung Kai", true) with { CanNext = false, CanSeek = false });

        Assert.False(vm.NextCommand.CanExecute(null));
        Assert.False(vm.SeekCommand.CanExecute(0.5));
        Assert.False(vm.CanSeek); // the seek bar binds to this (bindings can't call CanExecute)
        Assert.True(vm.PlayPauseCommand.CanExecute(null));
    }

    [Fact]
    public void Art_is_built_from_thumbnail_bytes()
    {
        var img = new DrawingImage();
        var src = new FakeMediaSource(Song("Blue", "Yung Kai", true) with { Thumbnail = [1, 2, 3] });

        var vm = new NowPlayingWidgetViewModel(src, clock, _ => img);

        Assert.Same(img, vm.Art);
    }
}
