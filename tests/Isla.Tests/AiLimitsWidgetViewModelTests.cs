using Isla.Settings;
using Isla.Widgets;
using Isla.Widgets.AiLimits;
using Isla.Widgets.ClockBattery;

namespace Isla.Tests;

public class AiLimitsWidgetViewModelTests
{
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private sealed class FakeProvider(string id, List<AiProviderSnapshot> snapshots) : IAiUsageProvider
    {
        public string ProviderId => id;
        public List<AiProviderSnapshot> Snapshots { get; set; } = snapshots;
        public IReadOnlyList<AiProviderSnapshot> ReadSnapshots(DateTimeOffset now) => Snapshots;
    }

    private static AiProviderSnapshot Snap(string id, string name, double dailyPct, double weeklyPct, string dayKey = "2026-11-29", string weekKey = "2026-W48") =>
        new(
            ProviderId: id,
            DisplayName: name,
            SourceLabel: "tokens",
            Primary: new UsageWindow("Today", dailyPct, $"{dailyPct:0}%", "resets 12h", dayKey),
            Secondary: new UsageWindow("Week", weeklyPct, $"{weeklyPct:0}%", "resets Mon", weekKey),
            HasData: true);

    [Fact]
    public void Startup_refresh_populates_providers_without_peeking_already_high_usage()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider("claude", [Snap("claude", "Claude Code", dailyPct: 85, weeklyPct: 40)]);
        var vm = new AiLimitsWidgetViewModel([provider], clock);

        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        vm.Refresh();

        Assert.Equal(WidgetIds.AiLimits, vm.Id);
        Assert.Equal(WidgetPriority.Never, vm.Priority);
        Assert.False(vm.IsActive);
        Assert.Single(vm.Providers);
        Assert.Equal(UsageAlertLevel.Warning, vm.Providers[0].PrimaryAlertLevel);
        Assert.Equal(0, peeks); // quiet on initial load
    }

    [Fact]
    public void Crossing_80_and_100_peeks_once_per_window_and_resets_on_new_window_key()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider("codex", [Snap("codex", "Codex", dailyPct: 50, weeklyPct: 30, dayKey: "w1")]);
        var vm = new AiLimitsWidgetViewModel([provider], clock);

        var peeks = new List<AiLimitPeekInfo>();
        vm.PeekRequested += (_, _) => { if (vm.LatestPeek is not null) peeks.Add(vm.LatestPeek); };

        vm.Refresh(); // initial seed at 50%
        Assert.Empty(peeks);

        // Cross 80% -> peek once.
        provider.Snapshots = [Snap("codex", "Codex", dailyPct: 82, weeklyPct: 30, dayKey: "w1")];
        vm.Refresh();
        Assert.Single(peeks);
        Assert.Equal(UsageAlertLevel.Warning, peeks[0].AlertLevel);

        // Still in 80..99% same window -> no duplicate peek.
        provider.Snapshots = [Snap("codex", "Codex", dailyPct: 91, weeklyPct: 30, dayKey: "w1")];
        vm.Refresh();
        Assert.Single(peeks);

        // Cross 100% -> peek once for Reached.
        provider.Snapshots = [Snap("codex", "Codex", dailyPct: 100, weeklyPct: 30, dayKey: "w1")];
        vm.Refresh();
        Assert.Equal(2, peeks.Count);
        Assert.Equal(UsageAlertLevel.Reached, peeks[1].AlertLevel);

        // Repeated refresh at 100% -> no spam.
        vm.Refresh();
        Assert.Equal(2, peeks.Count);

        // New reset window hits 80% -> peeks cleanly for the new window.
        provider.Snapshots = [Snap("codex", "Codex", dailyPct: 80, weeklyPct: 30, dayKey: "w2")];
        vm.Refresh();
        Assert.Equal(3, peeks.Count);
    }

    [Fact]
    public void Disabled_peeking_suppresses_threshold_peeks()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider("claude", [Snap("claude", "Claude Code", dailyPct: 40, weeklyPct: 20)]);
        var vm = new AiLimitsWidgetViewModel([provider], clock) { IsPeekingEnabled = false };

        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        vm.Refresh();
        provider.Snapshots = [Snap("claude", "Claude Code", dailyPct: 100, weeklyPct: 20)];
        vm.Refresh();

        Assert.Equal(0, peeks);
    }
}
