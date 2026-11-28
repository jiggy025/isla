using Isla.Widgets.NowPlaying;

namespace Isla.Tests;

public class AppNamesTests
{
    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "ZuneMusic")]
    [InlineData("MSEdge", "MSEdge")]
    [InlineData("", "")]
    public void FromAppId_makes_a_short_name(string appId, string expected) =>
        Assert.Equal(expected, AppNames.FromAppId(appId));
}
