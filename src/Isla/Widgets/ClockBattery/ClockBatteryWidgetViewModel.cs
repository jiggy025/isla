using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.ClockBattery;

public sealed record WorldClockEntry(string City, string TimeText);

/// <summary>
/// ViewModel for the Clock &amp; Battery widget (the "VM" in MVVM). It turns the raw clock
/// and battery data into ready-to-display strings, so the XAML view stays dumb.
/// <para>
/// ObservableObject (from CommunityToolkit.Mvvm) implements INotifyPropertyChanged:
/// raising PropertyChanged is how WPF bindings know to redraw.
/// </para>
/// </summary>
public sealed class ClockBatteryWidgetViewModel : ObservableObject, IWidget
{
    private readonly IClock clock;
    private readonly IBatteryProvider battery;
    private IReadOnlyList<(string City, TimeZoneInfo Zone)> zones;

    public ClockBatteryWidgetViewModel(IClock clock, IBatteryProvider battery, IReadOnlyList<string> worldClockTimeZoneIds)
    {
        this.clock = clock;
        this.battery = battery;
        zones = ResolveZones(worldClockTimeZoneIds);
        battery.Changed += (_, _) => Refresh();
        Refresh();
    }

    public string Id => "clock";
    public string Title => "Clock";
    public int Priority => WidgetPriority.Clock;
    public bool IsActive => true; // the fallback: always has something to show

    // Each property follows the same pattern: a private "backing field" plus a
    // setter that calls SetProperty. SetProperty only raises PropertyChanged when
    // the value really changed, so WPF doesn't redraw for nothing.
    private string timeText = "";
    public string TimeText { get => timeText; private set => SetProperty(ref timeText, value); }

    private string dateText = "";
    public string DateText { get => dateText; private set => SetProperty(ref dateText, value); }

    private bool showBattery;
    public bool ShowBattery { get => showBattery; private set => SetProperty(ref showBattery, value); }

    private string batteryText = "";
    public string BatteryText { get => batteryText; private set => SetProperty(ref batteryText, value); }

    private bool isCharging;
    public bool IsCharging { get => isCharging; private set => SetProperty(ref isCharging, value); }

    private string? remainingText;
    public string? RemainingText { get => remainingText; private set => SetProperty(ref remainingText, value); }

    private string collapsedText = "";
    public string CollapsedText { get => collapsedText; private set => SetProperty(ref collapsedText, value); }

    private IReadOnlyList<WorldClockEntry> worldClocks = [];
    public IReadOnlyList<WorldClockEntry> WorldClocks { get => worldClocks; private set => SetProperty(ref worldClocks, value); }

    /// <summary>Replaces the world clocks (from the settings window) and redraws.</summary>
    public void SetWorldClocks(IReadOnlyList<string> timeZoneIds)
    {
        zones = ResolveZones(timeZoneIds);
        Refresh();
    }

    /// <summary>Re-reads the clock and battery. Called every minute and on battery events.</summary>
    public void Refresh()
    {
        var now = clock.Now;
        TimeText = FormatTime(now);
        DateText = now.ToString("ddd, MMM d", CultureInfo.CurrentCulture);

        var status = battery.GetStatus();
        ShowBattery = status.HasBattery;
        BatteryText = status.HasBattery ? $"{status.Percent}%" : "";
        IsCharging = status.HasBattery && status.IsCharging;
        RemainingText = status.HasBattery && !status.IsCharging && status.Remaining is { } r
            ? FormatRemaining(r)
            : null;

        CollapsedText = ShowBattery ? $"{TimeText} · {BatteryText}" : TimeText;

        var list = new List<WorldClockEntry>(zones.Count);
        foreach (var (city, zone) in zones)
        {
            list.Add(new WorldClockEntry(city, FormatTime(TimeZoneInfo.ConvertTime(now, zone))));
        }
        WorldClocks = list;
    }

    // Newer Windows/ICU data puts a narrow no-break space (U+202F) before AM/PM.
    // Swap it for a normal space so text is predictable everywhere.
    internal static string FormatTime(DateTimeOffset t) =>
        t.ToString("t", CultureInfo.CurrentCulture).Replace(' ', ' ');

    private static string FormatRemaining(TimeSpan r)
    {
        var hours = (int)r.TotalHours;
        return hours > 0 ? $"{hours}h {r.Minutes}m left" : $"{r.Minutes}m left";
    }

    private static List<(string, TimeZoneInfo)> ResolveZones(IReadOnlyList<string> ids)
    {
        var result = new List<(string, TimeZoneInfo)>();
        foreach (var id in ids)
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
                var city = id[(id.LastIndexOf('/') + 1)..].Replace('_', ' ');
                result.Add((city, zone));
            }
            catch (TimeZoneNotFoundException)
            {
                // Typo in settings: skip it rather than crash.
            }
            catch (InvalidTimeZoneException)
            {
            }
        }
        return result;
    }
}
