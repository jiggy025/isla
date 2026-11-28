using System.Globalization;

namespace Isla.Widgets.NowPlaying;

/// <summary>Media-player style times: "1:05", "12:30", "1:02:03".</summary>
public static class TimeFormat
{
    public static string Format(TimeSpan t)
    {
        if (t < TimeSpan.Zero)
        {
            t = TimeSpan.Zero;
        }

        return t.TotalHours >= 1
            ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }
}
