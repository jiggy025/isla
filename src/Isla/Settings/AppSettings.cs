using Isla.Island;

namespace Isla.Settings;

/// <summary>
/// Everything the user can configure. Serialized to %APPDATA%\Isla\settings.json.
/// Property initializers are the defaults used when the file is new or broken.
/// </summary>
public sealed class AppSettings
{
    public IslandShape Shape { get; set; } = IslandShape.Notch;

    /// <summary>Windows device name like <c>\\.\DISPLAY1</c>; null = primary monitor.</summary>
    public string? MonitorDeviceName { get; set; }

    /// <summary>IANA time zone ids, e.g. "Asia/Tokyo".</summary>
    public List<string> WorldClockTimeZoneIds { get; set; } = [];

    public List<LauncherItem> LauncherItems { get; set; } = [];

    public TimerSettings Timer { get; set; } = new();

    /// <summary>Play a short sound for urgent events (timer finished...). Spec 5.4.</summary>
    public bool AlertSound { get; set; } = true;
}

/// <summary>Pomodoro lengths. Minutes are clamped to 1..180 when loaded.</summary>
public sealed class TimerSettings
{
    public int WorkMinutes { get; set; } = 25;
    public int ShortBreakMinutes { get; set; } = 5;
    public int LongBreakMinutes { get; set; } = 15;
    public int RoundsBeforeLongBreak { get; set; } = 4;
}
