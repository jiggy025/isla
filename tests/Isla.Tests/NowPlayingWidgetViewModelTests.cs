using System.Windows.Media;
using Isla.Audio;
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

        public IReadOnlyList<MediaPlayerInfo> Players { get; private set; } = [];

        public void SetPlayers(IReadOnlyList<MediaPlayerInfo> players)
        {
            Players = players;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Select(string appId) => Calls.Add($"select:{appId}");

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

    private MediaSnapshot Web(string title, string appName = "MSEdge") =>
        Song(title, "", playing: true) with { AppName = appName };

    [Fact]
    public void Title_drops_unread_counter_and_falls_back_to_app_when_only_a_counter()
    {
        var vm = Make(Web("(1) Facebook"));
        Assert.Equal("Facebook", vm.TitleText);
        Assert.Equal("Facebook", vm.CollapsedText);

        source.Set(Web("(3)"));
        Assert.Equal("MSEdge", vm.TitleText);
    }

    [Fact]
    public void Counter_change_is_not_a_new_track()
    {
        var vm = Make(Web("(1) Facebook"));
        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        source.Set(Web("(2) Facebook"));

        Assert.Equal(0, peeks);
    }

    [Fact]
    public void Source_line_has_no_separator_without_artist()
    {
        Assert.Equal("MSEdge", Make(Web("(1) Facebook")).SourceLineText);
        Assert.Equal("Yung Kai  ·  Spotify", Make(Song("Blue", "Yung Kai", playing: true)).SourceLineText);
    }

    private static readonly ImageSource EdgeIcon = new DrawingImage();
    private static readonly ImageSource AlbumArt = new DrawingImage();

    private NowPlayingWidgetViewModel MakeWithLookup(MediaSnapshot snapshot, Func<string, MediaAppInfo?> lookup)
    {
        source = new FakeMediaSource(snapshot);
        return new NowPlayingWidgetViewModel(source, clock, _ => AlbumArt, appInfoFor: lookup);
    }

    private static MediaAppInfo? EdgeOnly(string appId) =>
        appId == "MSEdge" ? new MediaAppInfo("Microsoft Edge", EdgeIcon) : null;

    [Fact]
    public void App_name_and_icon_come_from_lookup()
    {
        var vm = MakeWithLookup(Web("(1) Facebook") with { AppId = "MSEdge" }, EdgeOnly);

        Assert.Equal("Microsoft Edge", vm.AppName);
        Assert.Equal("Microsoft Edge", vm.SourceLineText);
        Assert.Same(EdgeIcon, vm.AppIcon);
        Assert.True(vm.ShowAppIcon);
        Assert.False(vm.ShowPlaceholder);
    }

    [Fact]
    public void Album_art_wins_over_app_icon_and_icon_returns_without_art()
    {
        var vm = MakeWithLookup(Web("Video") with { AppId = "MSEdge", Thumbnail = [1, 2, 3] }, EdgeOnly);
        Assert.Same(AlbumArt, vm.Art);
        Assert.False(vm.ShowAppIcon);
        Assert.False(vm.ShowPlaceholder);

        source.Set(Web("(1) Facebook") with { AppId = "MSEdge" });
        Assert.Null(vm.Art);
        Assert.True(vm.ShowAppIcon);
    }

    [Fact]
    public void Unknown_app_keeps_trimmed_name_and_placeholder()
    {
        var vm = MakeWithLookup(Web("(1) Facebook", appName: "Spotify") with { AppId = "Spotify.exe" }, EdgeOnly);

        Assert.Equal("Spotify", vm.AppName);
        Assert.False(vm.ShowAppIcon);
        Assert.True(vm.ShowPlaceholder);
    }

    [Fact]
    public void Lookup_runs_once_per_app()
    {
        var calls = 0;
        var vm = MakeWithLookup(Web("(1) Facebook") with { AppId = "MSEdge" }, id => { calls++; return EdgeOnly(id); });

        source.Set(Web("(2) Facebook") with { AppId = "MSEdge" });
        source.Set(Web("Other video") with { AppId = "MSEdge" });

        Assert.Equal(1, calls);
        Assert.Equal("Microsoft Edge", vm.AppName);
    }

    [Fact]
    public void Counter_only_title_falls_back_to_the_looked_up_app_name()
    {
        var vm = MakeWithLookup(Web("(3)") with { AppId = "MSEdge" }, EdgeOnly);

        Assert.Equal("Microsoft Edge", vm.TitleText);
    }

    [Fact]
    public void Throwing_lookup_still_updates_everything_and_is_not_retried()
    {
        var calls = 0;
        var vm = MakeWithLookup(Web("(1) Facebook") with { AppId = "MSEdge" },
            _ => { calls++; throw new System.ComponentModel.Win32Exception(5); });

        source.Set(Web("Other video") with { AppId = "MSEdge" });

        Assert.Equal("Other video", vm.TitleText);
        Assert.Equal("MSEdge", vm.SourceLineText);
        Assert.True(vm.IsActive);
        Assert.True(vm.ShowPlaceholder);
        Assert.Equal(1, calls);
    }

    private NowPlayingWidgetViewModel MakeWithPlayers(params MediaPlayerInfo[] players)
    {
        var vm = MakeWithLookup(Web("(1) Facebook") with { AppId = "MSEdge" }, EdgeOnly);
        source.SetPlayers(players);
        return vm;
    }

    private static readonly MediaPlayerInfo EdgePlaying = new("MSEdge", "MSEdge", IsPlaying: true);
    private static readonly MediaPlayerInfo SpotifyPaused = new("Spotify.exe", "Spotify", IsPlaying: false);

    [Fact]
    public void Switcher_hidden_with_one_player()
    {
        var vm = MakeWithPlayers(EdgePlaying);

        Assert.False(vm.HasMultiplePlayers);
    }

    [Fact]
    public void Switcher_lists_players_with_names_icons_and_selection()
    {
        var vm = MakeWithPlayers(EdgePlaying, SpotifyPaused);

        Assert.True(vm.HasMultiplePlayers);
        Assert.Equal(["Microsoft Edge", "Spotify"], vm.Players.Select(p => p.Name));
        Assert.Same(EdgeIcon, vm.Players[0].Icon);
        Assert.Null(vm.Players[1].Icon);
        Assert.Equal([true, false], vm.Players.Select(p => p.IsSelected));
        Assert.Equal([true, false], vm.Players.Select(p => p.IsPlaying));
    }

    [Fact]
    public void Selecting_a_player_calls_source_select()
    {
        var vm = MakeWithPlayers(EdgePlaying, SpotifyPaused);

        vm.SelectPlayerCommand.Execute(vm.Players[1]);

        Assert.Contains("select:Spotify.exe", source.Calls);
    }

    [Fact]
    public void Players_update_in_place_when_play_state_changes()
    {
        var vm = MakeWithPlayers(EdgePlaying, SpotifyPaused);
        var spotify = vm.Players[1];

        source.SetPlayers([EdgePlaying, SpotifyPaused with { IsPlaying = true }]);
        source.Set(Song("Blue", "Yung Kai", playing: true) with { AppId = "Spotify.exe" });

        Assert.Same(spotify, vm.Players[1]);
        Assert.True(spotify.IsPlaying);
        Assert.True(spotify.IsSelected);
        Assert.False(vm.Players[0].IsSelected);
    }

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

    private sealed class FakeSpectrumSource : IAudioSpectrumSource
    {
        public bool IsActive { get; private set; }
        public List<bool> ActiveCalls { get; } = [];
        public float[] NextBands { get; set; } = [0.2f, 0.5f, 0.8f, 0.4f];

        public void SetActive(bool active)
        {
            IsActive = active;
            ActiveCalls.Add(active);
        }

        public void ReadBands(Span<float> destination)
        {
            var count = Math.Min(destination.Length, NextBands.Length);
            for (var i = 0; i < count; i++)
            {
                destination[i] = NextBands[i];
            }
        }

        public void Restart() { }
        public void Dispose() { }
    }

    [Fact]
    public void Visualizer_activates_only_when_host_requests_it_and_track_is_playing()
    {
        var spectrum = new FakeSpectrumSource();
        source = new FakeMediaSource(Song("Blue", "Yung Kai", playing: false));
        var vm = new NowPlayingWidgetViewModel(source, clock, spectrumSource: spectrum);

        vm.SetVisualizerActive(true);
        Assert.False(vm.IsVisualizerActive);
        Assert.False(spectrum.IsActive);

        source.Set(Song("Blue", "Yung Kai", playing: true));
        Assert.True(vm.IsVisualizerActive);
        Assert.True(spectrum.IsActive);

        vm.SetVisualizerActive(false);
        Assert.False(vm.IsVisualizerActive);
        Assert.False(spectrum.IsActive);
    }

    [Fact]
    public void Pausing_or_ending_session_immediately_stops_visualizer_capture()
    {
        var spectrum = new FakeSpectrumSource();
        source = new FakeMediaSource(Song("Blue", "Yung Kai", playing: true));
        var vm = new NowPlayingWidgetViewModel(source, clock, spectrumSource: spectrum);

        vm.SetVisualizerActive(true);
        Assert.True(vm.IsVisualizerActive);
        Assert.True(spectrum.IsActive);

        source.Set(Song("Blue", "Yung Kai", playing: false));
        Assert.False(vm.IsVisualizerActive);
        Assert.False(spectrum.IsActive);

        source.Set(Song("Blue", "Yung Kai", playing: true));
        Assert.True(vm.IsVisualizerActive);
        Assert.True(spectrum.IsActive);

        source.Set(MediaSnapshot.None);
        Assert.False(vm.IsVisualizerActive);
        Assert.False(spectrum.IsActive);
    }

    [Fact]
    public void ReadSpectrumBands_forwards_to_spectrum_source()
    {
        var spectrum = new FakeSpectrumSource { NextBands = [0.1f, 0.4f, 0.7f, 0.9f] };
        source = new FakeMediaSource(Song("Blue", "Yung Kai", playing: true));
        var vm = new NowPlayingWidgetViewModel(source, clock, spectrumSource: spectrum);

        Span<float> bands = stackalloc float[4];
        vm.ReadSpectrumBands(bands);

        Assert.Equal([0.1f, 0.4f, 0.7f, 0.9f], bands.ToArray());
    }

    [Fact]
    public void AccentBrush_updates_when_art_or_pill_background_changes_and_clears_when_session_ends()
    {
        var img1 = new DrawingImage();
        var img2 = new DrawingImage();
        var brush1 = new SolidColorBrush(Colors.LimeGreen);
        var brush2 = new SolidColorBrush(Colors.DeepSkyBlue);
        var calls = 0;

        source = new FakeMediaSource(Song("Blue", "Yung Kai", playing: true) with { Thumbnail = [1] });
        var vm = new NowPlayingWidgetViewModel(
            source,
            clock,
            bytes => bytes[0] == 1 ? img1 : img2,
            accentBrushFor: (img, bg) =>
            {
                calls++;
                if (ReferenceEquals(img, img1)) return bg == Colors.White ? brush2 : brush1;
                if (ReferenceEquals(img, img2)) return brush2;
                return null;
            });

        Assert.Same(brush1, vm.AccentBrush);
        Assert.Equal(1, calls);

        // Same thumbnail bytes (e.g. seek/pause): should not recompute accent.
        source.Set(source.Current with { Position = TimeSpan.FromSeconds(5) });
        Assert.Equal(1, calls);

        // Theme switch: recomputes accent for new background.
        vm.SetPillBackground(Colors.White);
        Assert.Same(brush2, vm.AccentBrush);
        Assert.Equal(2, calls);

        // Session ends: clears accent back to null.
        source.Set(MediaSnapshot.None);
        Assert.Null(vm.AccentBrush);
    }
}
