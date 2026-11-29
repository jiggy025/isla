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

    /// <summary>Saved monitor-local DIP anchor (pill horizontal center X, pill top Y) when Floating; null = top-center.</summary>
    public double? FloatingCenterXDip { get; set; }

    public double? FloatingTopDip { get; set; }

    /// <summary>IANA time zone ids, e.g. "Asia/Tokyo".</summary>
    public List<string> WorldClockTimeZoneIds { get; set; } = [];

    public List<LauncherItem> LauncherItems { get; set; } = [];

    public TimerSettings Timer { get; set; } = new();

    /// <summary>Daily and weekly limits &amp; peek preferences for the AI Limits widget.</summary>
    public AiLimitsSettings AiLimits { get; set; } = new();

    /// <summary>Play a short sound for urgent events (timer finished...). Spec 5.4.</summary>
    public bool AlertSound { get; set; } = true;

    /// <summary>Every widget, in display order, each on or off.</summary>
    public List<WidgetSetting> Widgets { get; set; } = WidgetIds.DefaultOrder.Select(id => new WidgetSetting { Id = id }).ToList();

    /// <summary>Cherry-picked apps shown in General Space (max 6).</summary>
    public List<WatchedAppSetting> GeneralApps { get; set; } = [];

    public const int MaxGeneralApps = 6;

    /// <summary>"#RRGGBB" or "#AARRGGBB".</summary>
    public string BackgroundColor { get; set; } = DefaultBackground;

    /// <summary>Null = pick white or near-black automatically to suit the background.</summary>
    public string? TextColor { get; set; }

    public bool HideInFullScreen { get; set; } = true;

    /// <summary>While hidden, pointing at the top edge brings the island back.</summary>
    public bool HoverToShow { get; set; }

    /// <summary>0 = off; otherwise hide again this many seconds after being brought back.</summary>
    public int HideAgainSeconds { get; set; }

    public const string DefaultBackground = "#FF0E0E0E";
}

/// <summary>One app cherry-picked by the user to appear in General Space.</summary>
public sealed class WatchedAppSetting
{
    public string Key { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? AppUserModelId { get; set; }
    public string? ExecutablePath { get; set; }
    public string? IconPath { get; set; }
}

/// <summary>One row of the widget list: which widget, and whether it's shown.</summary>
public sealed class WidgetSetting
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

/// <summary>The fixed ids of Isla's widgets (they match each widget's IWidget.Id).</summary>
public static class WidgetIds
{
    public const string Clock = "clock";
    public const string Media = "media";
    public const string Timer = "timer";
    public const string Notes = "notes";
    public const string Clipboard = "clipboard";
    public const string Volume = "volume";
    public const string Launcher = "launcher";
    public const string Inbox = "inbox";
    public const string Claude = "claude";
    public const string AiLimits = "ai-limits";

    public static IReadOnlyList<string> DefaultOrder { get; } = [Clock, Media, Timer, Notes, Clipboard, Volume, Launcher, Inbox, Claude, AiLimits];
}

/// <summary>Pomodoro lengths. Minutes are clamped to 1..180 when loaded.</summary>
public sealed class TimerSettings
{
    public int WorkMinutes { get; set; } = 25;
    public int ShortBreakMinutes { get; set; } = 5;
    public int LongBreakMinutes { get; set; } = 15;
    public int RoundsBeforeLongBreak { get; set; } = 4;
}

/// <summary>Configured daily/weekly budgets and alert behavior for the AI Limits widget.</summary>
public sealed class AiLimitsSettings
{
    public bool LimitPeeksEnabled { get; set; } = true;
    public long ClaudeDailyTokens { get; set; } = 5_000_000;
    public long ClaudeWeeklyTokens { get; set; } = 25_000_000;
    public int AntigravityDailyTurns { get; set; } = 50;
    public int AntigravityWeeklyTurns { get; set; } = 250;
    public List<CustomAiLimitSetting> CustomAgents { get; set; } = [];
}

/// <summary>One custom turn-based AI limit tracker configured by the user.</summary>
public sealed class CustomAiLimitSetting
{
    public string Key { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int DailyTurns { get; set; } = 50;
    public int WeeklyTurns { get; set; } = 250;
}
