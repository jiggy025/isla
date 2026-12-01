using Isla.Widgets.NowPlaying;

namespace Isla.Tests;

public class MediaSessionChooserTests
{
    private static MediaSessionState Playing(string id) => new(id, IsPlaying: true);
    private static MediaSessionState Paused(string id) => new(id, IsPlaying: false);

    private readonly MediaSessionChooser chooser = new();

    [Fact]
    public void Windows_current_wins_while_playing() =>
        Assert.Equal("Spotify.exe", chooser.Choose([Playing("MSEdge"), Playing("Spotify.exe")], "Spotify.exe"));

    [Fact]
    public void Playing_app_wins_over_paused_windows_current() =>
        Assert.Equal("Spotify.exe", chooser.Choose([Paused("MSEdge"), Playing("Spotify.exe")], "MSEdge"));

    [Fact]
    public void Paused_current_is_kept_when_nothing_plays() =>
        Assert.Equal("MSEdge", chooser.Choose([Paused("Spotify.exe"), Paused("MSEdge")], "MSEdge"));

    [Fact]
    public void Pin_wins_over_a_playing_app()
    {
        chooser.Choose([Playing("MSEdge"), Paused("Spotify.exe")], "MSEdge");

        chooser.Pin("Spotify.exe");

        Assert.Equal("Spotify.exe", chooser.Choose([Playing("MSEdge"), Paused("Spotify.exe")], "MSEdge"));
    }

    [Fact]
    public void Pin_is_dropped_when_another_app_starts_playing()
    {
        chooser.Choose([Paused("MSEdge"), Playing("Spotify.exe")], "Spotify.exe");
        chooser.Pin("Spotify.exe");

        // Edge goes paused -> playing: a new video, so automatic choice resumes.
        var chosen = chooser.Choose([Playing("MSEdge"), Playing("Spotify.exe")], "MSEdge");

        Assert.Equal("MSEdge", chosen);
        Assert.Null(chooser.PinnedId);
    }

    [Fact]
    public void Pin_is_dropped_when_its_app_closes()
    {
        chooser.Choose([Paused("MSEdge"), Playing("Spotify.exe")], "Spotify.exe");
        chooser.Pin("MSEdge");

        Assert.Equal("Spotify.exe", chooser.Choose([Playing("Spotify.exe")], "Spotify.exe"));
        Assert.Null(chooser.PinnedId);

        // Edge coming back later is not pinned again.
        Assert.Equal("Spotify.exe", chooser.Choose([Paused("MSEdge"), Playing("Spotify.exe")], "Spotify.exe"));
    }

    [Fact]
    public void Both_playing_keeps_windows_current()
    {
        IReadOnlyList<MediaSessionState> both = [Playing("MSEdge"), Playing("Spotify.exe")];

        Assert.Equal("Spotify.exe", chooser.Choose(both, "Spotify.exe"));
        Assert.Equal("Spotify.exe", chooser.Choose(both, "Spotify.exe"));
        Assert.Equal("Spotify.exe", chooser.Choose(both, "Spotify.exe"));
    }

    [Fact]
    public void No_sessions_is_null() => Assert.Null(chooser.Choose([], null));
}
