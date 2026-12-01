using System.Text.RegularExpressions;

namespace Isla.Widgets.NowPlaying;

/// <summary>Tidies the titles media apps report.</summary>
public static class MediaTitles
{
    // "(1) ", "(12+) " at the very start. A plain compiled Regex, not [GeneratedRegex]:
    // source generators don't run in WPF's temporary (_wpftmp) build, like the MVVM ones.
    private static readonly Regex UnreadCounter = new(@"^\(\d+\+?\)\s*", RegexOptions.Compiled);

    /// <summary>
    /// Drops a leading unread counter, e.g. "(1) Facebook" → "Facebook". Sites that don't
    /// tell the browser what's playing get their tab title shown, counter included.
    /// </summary>
    public static string Clean(string title) => UnreadCounter.Replace(title, "").Trim();
}
