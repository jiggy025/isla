using System.Globalization;
using Isla.Widgets.ClockBattery;

namespace Isla.Tests;

public sealed class ClockBatteryWidgetViewModelTests : IDisposable
{
    // "Test double" pattern: fakes stand in for the real clock/battery so tests are repeatable.
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private sealed class FakeBattery(BatteryStatus status) : IBatteryProvider
    {
        private BatteryStatus status = status;
        public event EventHandler? Changed;
        public BatteryStatus GetStatus() => status;

        public void Raise(BatteryStatus next)
        {
            status = next;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private readonly CultureInfo originalCulture = CultureInfo.CurrentCulture;
    private readonly FakeClock clock = new(new DateTimeOffset(2026, 11, 27, 14, 5, 0, TimeSpan.FromHours(8)));
    private readonly FakeBattery noBattery = new(new BatteryStatus(false, 0, false, null));

    public ClockBatteryWidgetViewModelTests() => CultureInfo.CurrentCulture = new CultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = originalCulture;

    private ClockBatteryWidgetViewModel Make(BatteryStatus status) =>
        new(clock, new FakeBattery(status), []);

    [Fact]
    public void Desktop_without_battery_hides_battery()
    {
        var vm = Make(new BatteryStatus(false, 0, false, null));

        Assert.False(vm.ShowBattery);
        Assert.Equal("2:05 PM", vm.CollapsedText);
    }

    [Fact]
    public void Laptop_shows_percent_in_collapsed_text()
    {
        var vm = Make(new BatteryStatus(true, 87, false, TimeSpan.FromMinutes(135)));

        Assert.True(vm.ShowBattery);
        Assert.Equal("87%", vm.BatteryText);
        Assert.Equal("2h 15m left", vm.RemainingText);
        Assert.Equal("2:05 PM · 87%", vm.CollapsedText);
    }

    [Fact]
    public void Under_an_hour_remaining_drops_the_hours()
    {
        Assert.Equal("45m left", Make(new BatteryStatus(true, 20, false, TimeSpan.FromMinutes(45))).RemainingText);
    }

    [Fact]
    public void Unknown_or_charging_remaining_time_shows_no_remaining_text()
    {
        Assert.Null(Make(new BatteryStatus(true, 50, false, null)).RemainingText);
        Assert.Null(Make(new BatteryStatus(true, 50, true, TimeSpan.FromHours(1))).RemainingText);
    }

    [Fact]
    public void Battery_change_event_refreshes()
    {
        var fake = new FakeBattery(new BatteryStatus(true, 50, false, null));
        var vm = new ClockBatteryWidgetViewModel(clock, fake, []);

        fake.Raise(new BatteryStatus(true, 49, false, null));

        Assert.Equal("49%", vm.BatteryText);
    }

    [Fact]
    public void Refresh_picks_up_new_time()
    {
        var vm = Make(new BatteryStatus(false, 0, false, null));

        clock.Now = clock.Now.AddMinutes(1);
        vm.Refresh();

        Assert.Equal("2:06 PM", vm.TimeText);
        Assert.Equal("Fri, Nov 27", vm.DateText);
    }

    [Fact]
    public void World_clocks_use_iana_ids_and_skip_invalid_ones()
    {
        var vm = new ClockBatteryWidgetViewModel(clock, noBattery, ["Asia/Tokyo", "Not/AZone"]);

        var e = Assert.Single(vm.WorldClocks);
        Assert.Equal("Tokyo", e.City);
        Assert.Equal("3:05 PM", e.TimeText);
    }

    [Fact]
    public void SetWorldClocks_replaces_list()
    {
        var vm = new ClockBatteryWidgetViewModel(clock, noBattery, ["Asia/Tokyo"]);

        vm.SetWorldClocks(["Europe/London", "America/New_York"]);

        Assert.Equal(["London", "New York"], vm.WorldClocks.Select(w => w.City));
    }

    [Fact]
    public void Clock_is_always_active_with_clock_priority()
    {
        var vm = Make(new BatteryStatus(false, 0, false, null));

        Assert.True(vm.IsActive);
        Assert.Equal(Isla.Widgets.WidgetPriority.Clock, vm.Priority);
    }
}
