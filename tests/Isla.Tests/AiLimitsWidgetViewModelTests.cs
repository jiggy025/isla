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

    private static AiProviderSnapshot Snap(
        string id,
        string name,
        double fiveHourUsedPct,
        double weeklyUsedPct,
        string fiveHourKey = "5h:1",
        string weekKey = "7d:1",
        bool hasData = true,
        string? statusHint = null) =>
        new(
            ProviderId: id,
            DisplayName: name,
            BadgeText: hasData ? "Pro" : "",
            FiveHour: new UsageWindow("5h limit", fiveHourUsedPct, $"{fiveHourUsedPct:0}%", "Resets in 3h 18m", fiveHourKey, ShowRemaining: false, HasData: hasData),
            Weekly: new UsageWindow("Weekly limit", weeklyUsedPct, $"{weeklyUsedPct:0}%", "Resets in 4d 22h", weekKey, ShowRemaining: false, HasData: hasData),
            HasData: hasData,
            StatusHint: statusHint);

    [Fact]
    public void Startup_refresh_populates_providers_without_peeking_already_high_usage()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider("claude", [Snap("claude", "Claude", fiveHourUsedPct: 85, weeklyUsedPct: 40)]);
        var vm = new AiLimitsWidgetViewModel([provider], clock);

        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        vm.Refresh();

        Assert.Equal(WidgetIds.AiLimits, vm.Id);
        Assert.Equal(WidgetPriority.Never, vm.Priority);
        Assert.False(vm.IsActive);
        Assert.Single(vm.Providers);
        Assert.Equal(UsageAlertLevel.Warning, vm.Providers[0].FiveHourAlertLevel);
        Assert.Equal("Pro", vm.Providers[0].BadgeText);
        Assert.Equal(0, peeks); // quiet on initial load
    }

    [Fact]
    public void Crossing_80_and_100_peeks_once_per_window_and_resets_on_new_window_key()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider("codex", [Snap("codex", "Codex", fiveHourUsedPct: 50, weeklyUsedPct: 30, fiveHourKey: "w1")]);
        var vm = new AiLimitsWidgetViewModel([provider], clock);

        var peeks = new List<AiLimitPeekInfo>();
        vm.PeekRequested += (_, _) => { if (vm.LatestPeek is not null) peeks.Add(vm.LatestPeek); };

        vm.Refresh(); // initial seed at 50%
        Assert.Empty(peeks);

        // Cross 80% -> peek once.
        provider.Snapshots = [Snap("codex", "Codex", fiveHourUsedPct: 82, weeklyUsedPct: 30, fiveHourKey: "w1")];
        vm.Refresh();
        Assert.Single(peeks);
        Assert.Equal(UsageAlertLevel.Warning, peeks[0].AlertLevel);

        // Still in 80..99% same window -> no duplicate peek.
        provider.Snapshots = [Snap("codex", "Codex", fiveHourUsedPct: 91, weeklyUsedPct: 30, fiveHourKey: "w1")];
        vm.Refresh();
        Assert.Single(peeks);

        // Cross 100% -> peek once for Reached.
        provider.Snapshots = [Snap("codex", "Codex", fiveHourUsedPct: 100, weeklyUsedPct: 30, fiveHourKey: "w1")];
        vm.Refresh();
        Assert.Equal(2, peeks.Count);
        Assert.Equal(UsageAlertLevel.Reached, peeks[1].AlertLevel);

        // Repeated refresh at 100% -> no spam.
        vm.Refresh();
        Assert.Equal(2, peeks.Count);

        // New reset window hits 80% -> peeks cleanly for the new window.
        provider.Snapshots = [Snap("codex", "Codex", fiveHourUsedPct: 80, weeklyUsedPct: 30, fiveHourKey: "w2")];
        vm.Refresh();
        Assert.Equal(3, peeks.Count);
    }

    [Fact]
    public void In_place_refresh_updates_badge_and_status_hint_and_never_peeks_empty_windows()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider(
            "antigravity",
            [Snap("antigravity", "Antigravity", fiveHourUsedPct: 0, weeklyUsedPct: 0, hasData: false, statusHint: "Connect in Settings")]);
        var vm = new AiLimitsWidgetViewModel([provider], clock);

        vm.Refresh();
        var row = Assert.Single(vm.Providers);
        Assert.False(row.HasData);
        Assert.Equal("Connect in Settings", row.StatusHint);

        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        provider.Snapshots = [Snap("antigravity", "Antigravity", fiveHourUsedPct: 36, weeklyUsedPct: 62, hasData: true, statusHint: null)];
        vm.Refresh();

        Assert.Same(row, vm.Providers[0]);
        Assert.True(row.HasData);
        Assert.Null(row.StatusHint);
        Assert.Equal("Pro", row.BadgeText);
        Assert.Contains(nameof(AiProviderRowViewModel.BadgeText), changed);
        Assert.Contains(nameof(AiProviderRowViewModel.StatusHint), changed);
    }

    private sealed class FakeProber : IAiLimitsCliProber
    {
        public List<(string ProviderId, bool Force)> Calls { get; } = [];
        public bool? IsAuthLoggedIn(string providerId) => null;

        public Task<bool> ProbeAsync(string providerId, bool force = false, CancellationToken ct = default)
        {
            Calls.Add((providerId, force));
            return Task.FromResult(true);
        }

        public Task<bool> SignInAsync(string providerId, CancellationToken ct = default) =>
            Task.FromResult(true);
    }

    [Fact]
    public async Task Background_probe_gate_skips_passive_probes_but_manual_refresh_still_forces_probe()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider("antigravity", [Snap("antigravity", "Antigravity", fiveHourUsedPct: 40, weeklyUsedPct: 60)]);
        var prober = new FakeProber();
        var vm = new AiLimitsWidgetViewModel([provider], clock, prober) { IsBackgroundProbeEnabled = false };

        await vm.ProbeAndRefreshAsync(force: false);
        Assert.Empty(prober.Calls); // passive background probing suppressed!

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Contains(("antigravity", true), prober.Calls); // explicit user click still probes!
    }

    [Fact]
    public async Task RunProviderActionCommand_invokes_action_callback_and_refreshes()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var snap = new AiProviderSnapshot(
            "claude",
            "Claude",
            "",
            new UsageWindow("5h limit", 0, "\u2014", "", "5h:none", true, HasData: false),
            new UsageWindow("Weekly limit", 0, "\u2014", "", "7d:none", true, HasData: false),
            HasData: false,
            StatusHint: "Sign in: claude auth login",
            ActionLabel: "Sign in",
            ActionKind: AiProviderActionKind.SignInCli);
        var provider = new FakeProvider("claude", [snap]);
        (string Id, AiProviderActionKind Kind)? invoked = null;
        var vm = new AiLimitsWidgetViewModel(
            [provider],
            clock,
            onProviderAction: (id, kind) =>
            {
                invoked = (id, kind);
                return Task.CompletedTask;
            });

        vm.Refresh();
        var row = Assert.Single(vm.Providers);
        Assert.True(row.HasAction);
        Assert.Equal("Sign in", row.ActionLabel);

        await vm.RunProviderActionCommand.ExecuteAsync(row);
        Assert.Equal(("claude", AiProviderActionKind.SignInCli), invoked);
    }

    [Fact]
    public async Task RefreshCommand_probes_connected_providers_with_force_and_refreshes()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider("antigravity", [Snap("antigravity", "Antigravity", fiveHourUsedPct: 40, weeklyUsedPct: 60)]);
        var prober = new FakeProber();
        var vm = new AiLimitsWidgetViewModel([provider], clock, prober);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Contains(("antigravity", true), prober.Calls);
        Assert.Single(vm.Providers);
    }

    [Fact]
    public void Disabled_peeking_suppresses_threshold_peeks()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider("claude", [Snap("claude", "Claude", fiveHourUsedPct: 40, weeklyUsedPct: 20)]);
        var vm = new AiLimitsWidgetViewModel([provider], clock) { IsPeekingEnabled = false };

        var peeks = 0;
        vm.PeekRequested += (_, _) => peeks++;

        vm.Refresh();
        provider.Snapshots = [Snap("claude", "Claude", fiveHourUsedPct: 100, weeklyUsedPct: 20)];
        vm.Refresh();

        Assert.Equal(0, peeks);
    }
}
