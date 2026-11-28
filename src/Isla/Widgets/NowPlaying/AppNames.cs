namespace Isla.Widgets.NowPlaying;

/// <summary>Turns the app id Windows reports for a media session into a short display name.</summary>
public static class AppNames
{
    /// <example>
    /// "Spotify.exe" → "Spotify";
    /// "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify" → "Spotify" (Store apps: "package!app");
    /// "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic" → "ZuneMusic".
    /// </example>
    public static string FromAppId(string appId)
    {
        var name = appId;
        var bang = name.LastIndexOf('!');
        if (bang >= 0)
        {
            name = name[(bang + 1)..];
        }
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }
        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name[(dot + 1)..] : name;
    }
}
