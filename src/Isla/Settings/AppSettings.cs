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
}
