using System.Text.Json.Nodes;
using Isla.Hook;
using Isla.Settings;
using Isla.Widgets.AiLimits;

namespace Isla.Tests;

public sealed class AiUsageProvidersTests : IDisposable
{
    private readonly string tempDir =
        Path.Combine(Path.GetTempPath(), "IslaAiLimitsTests", Guid.NewGuid().ToString("N"));

    public AiUsageProvidersTests() => Directory.CreateDirectory(tempDir);

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FakeStatusLineController : IAiStatusLineController
    {
        public HashSet<string> InstalledClis { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Connected { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? ResolveCliExecutablePath(string providerId) =>
            InstalledClis.Contains(providerId) ? $@"C:\fake\{providerId}.exe" : null;

        public bool IsCliInstalled(string providerId) => InstalledClis.Contains(providerId);

        public bool IsConnected(string providerId) => Connected.Contains(providerId);

        public bool Connect(string providerId, out string? error)
        {
            error = null;
            Connected.Add(providerId);
            return true;
        }

        public bool Disconnect(string providerId, out string? error)
        {
            error = null;
            Connected.Remove(providerId);
            return true;
        }
    }

    [Fact]
    public void StatusLineCacheUsageProvider_reports_install_hint_then_connect_then_waiting_before_first_snapshot()
    {
        var cachePath = Path.Combine(tempDir, "ai-limits-cache.json");
        var controller = new FakeStatusLineController();
        var settings = new AiLimitsSettings { ShowRemainingPercent = true };
        var agyProvider = new StatusLineCacheUsageProvider("antigravity", "Antigravity", () => settings, controller, cachePath);
        var claudeProvider = new StatusLineCacheUsageProvider("claude", "Claude", () => settings, controller, cachePath);
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

        // Neither CLI installed -> clear install hints + Install action pill.
        var agyUninstalled = Assert.Single(agyProvider.ReadSnapshots(now));
        Assert.False(agyUninstalled.HasData);
        Assert.Equal("Install agy CLI", agyUninstalled.StatusHint);
        Assert.Equal("Install", agyUninstalled.ActionLabel);
        Assert.Equal(AiProviderActionKind.InstallCli, agyUninstalled.ActionKind);
        Assert.False(agyUninstalled.FiveHour.HasData);
        Assert.Equal("\u2014", agyUninstalled.FiveHour.ValueText);

        var claudeUninstalled = Assert.Single(claudeProvider.ReadSnapshots(now));
        Assert.Equal("Install Claude Code CLI", claudeUninstalled.StatusHint);
        Assert.Equal("Install", claudeUninstalled.ActionLabel);
        Assert.Equal(AiProviderActionKind.InstallCli, claudeUninstalled.ActionKind);

        // Installed but not connected -> Connect in Settings + 1-click Enable action pill.
        controller.InstalledClis.Add("antigravity");
        var notConnected = Assert.Single(agyProvider.ReadSnapshots(now));
        Assert.Equal("Connect in Settings", notConnected.StatusHint);
        Assert.Equal("Enable", notConnected.ActionLabel);
        Assert.Equal(AiProviderActionKind.ConnectStatusLine, notConnected.ActionKind);

        // Installed and connected -> Waiting for CLI session (no action button).
        controller.Connected.Add("antigravity");
        var waiting = Assert.Single(agyProvider.ReadSnapshots(now));
        Assert.False(waiting.HasData);
        Assert.Equal("Waiting for CLI session", waiting.StatusHint);
        Assert.Null(waiting.ActionLabel);
        Assert.Equal(AiProviderActionKind.None, waiting.ActionKind);
    }

    [Fact]
    public void FileAiStatusLineController_detects_cli_executables_and_auto_connects_installed_clis_by_default()
    {
        var binDir = Path.Combine(tempDir, "fake-bin");
        Directory.CreateDirectory(binDir);
        File.WriteAllText(Path.Combine(binDir, "agy.cmd"), "@echo off");

        var claudeSettings = Path.Combine(tempDir, ".claude", "settings.json");
        var agySettings = Path.Combine(tempDir, ".gemini", "antigravity-cli", "settings.json");
        var fakeHook = Path.Combine(tempDir, "Isla.Hook.exe");
        File.WriteAllText(fakeHook, "stub");

        var controller = new FileAiStatusLineController(
            claudeSettings,
            agySettings,
            () => fakeHook,
            searchDirectories: [binDir]);

        Assert.True(controller.IsCliInstalled("antigravity"));
        Assert.False(controller.IsCliInstalled("claude"));

        // Unexpanded %ENV% entries in PATH (when Windows HKCU\Environment\Path is REG_SZ) are still resolved.
        var expanded = FileAiStatusLineController.ExpandPathEntry("%LOCALAPPDATA%\\agy\\bin");
        Assert.DoesNotContain("%LOCALAPPDATA%", expanded, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("agy", "bin"), expanded, StringComparison.OrdinalIgnoreCase);

        // Startup auto-connect enables installed CLI by default, skips uninstalled CLI.
        var aiSettings = new AiLimitsSettings();
        controller.EnsureDefaultConnections(aiSettings);

        Assert.True(controller.IsConnected("antigravity"));
        Assert.False(controller.IsConnected("claude"));

        // If user explicitly turned it off, startup auto-connect respects opt-out.
        Assert.True(controller.Disconnect("antigravity", out _));
        aiSettings.AntigravityStatusLineUserDisabled = true;
        controller.EnsureDefaultConnections(aiSettings);
        Assert.False(controller.IsConnected("antigravity"));
    }

    [Fact]
    public void StatusLineCacheUsageProvider_formats_remaining_vs_used_and_auto_resets_expired_windows()
    {
        var cachePath = Path.Combine(tempDir, "ai-limits-cache.json");
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
        AiLimitsCacheStore.Upsert(
            cachePath,
            new StatusLineLimitSnapshot(
                "antigravity",
                "Gemini Models",
                new StatusLineLimitWindow(36.0, now.AddHours(3).AddMinutes(18)),
                new StatusLineLimitWindow(62.0, now.AddDays(4).AddHours(22)),
                now));

        var settings = new AiLimitsSettings { ShowRemainingPercent = true };
        var provider = new StatusLineCacheUsageProvider("antigravity", "Antigravity", () => settings, cachePath: cachePath);

        var remainingSnap = Assert.Single(provider.ReadSnapshots(now));
        Assert.True(remainingSnap.HasData);
        Assert.Null(remainingSnap.StatusHint);
        Assert.Equal("Gemini Models", remainingSnap.BadgeText);
        Assert.Equal("5h limit", remainingSnap.FiveHour.Label);
        Assert.Equal("64% left", remainingSnap.FiveHour.ValueText);
        Assert.Equal("Resets in 3h 18m", remainingSnap.FiveHour.ResetText);
        Assert.Equal(0.64, remainingSnap.FiveHour.FillFraction, 2);
        Assert.Equal("Weekly limit", remainingSnap.Weekly.Label);
        Assert.Equal("38% left", remainingSnap.Weekly.ValueText);
        Assert.Equal("Resets in 4d 22h", remainingSnap.Weekly.ResetText);
        Assert.Equal(0.38, remainingSnap.Weekly.FillFraction, 2);

        // Toggle to "% used" mode.
        settings.ShowRemainingPercent = false;
        var usedSnap = Assert.Single(provider.ReadSnapshots(now));
        Assert.Equal("36%", usedSnap.FiveHour.ValueText);
        Assert.Equal(0.36, usedSnap.FiveHour.FillFraction, 2);
        Assert.Equal("62%", usedSnap.Weekly.ValueText);

        // Advance past the 5h reset timestamp -> 5h auto-resets to 0% used / Ready while Weekly stays intact.
        var afterFiveHourReset = now.AddHours(4);
        var expiredSnap = Assert.Single(provider.ReadSnapshots(afterFiveHourReset));
        Assert.Equal(0.0, expiredSnap.FiveHour.UsedPercent, 2);
        Assert.Equal("0%", expiredSnap.FiveHour.ValueText);
        Assert.Equal("Ready", expiredSnap.FiveHour.ResetText);
        Assert.Equal(62.0, expiredSnap.Weekly.UsedPercent, 2);
    }

    [Fact]
    public void CodexUsageProvider_reads_rate_limits_respects_show_remaining_and_zeroes_expired_windows()
    {
        var sessionsDir = Path.Combine(tempDir, "codex-sessions", "2026", "11", "29");
        Directory.CreateDirectory(sessionsDir);

        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var primaryResetFuture = now.AddHours(2).AddMinutes(15).ToUnixTimeSeconds();
        var secondaryResetFuture = now.AddDays(3).ToUnixTimeSeconds();

        var line = "{\"timestamp\":\"" + now.ToString("O") + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":null,\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"used_percent\":35.5,\"window_minutes\":300,\"resets_at\":" + primaryResetFuture + "},\"secondary\":{\"used_percent\":62.0,\"window_minutes\":10080,\"resets_at\":" + secondaryResetFuture + "},\"plan_type\":\"plus\"}}}";
        File.WriteAllText(Path.Combine(sessionsDir, "rollout-1.jsonl"), line + "\n");

        var settings = new AiLimitsSettings { ShowRemainingPercent = true };
        var provider = new CodexUsageProvider(Path.Combine(tempDir, "codex-sessions"), () => settings);

        var live = Assert.Single(provider.ReadSnapshots(now));
        Assert.Equal("codex", live.ProviderId);
        Assert.True(live.HasData);
        Assert.Equal("Plus", live.BadgeText);
        Assert.Equal("5h limit", live.FiveHour.Label);
        Assert.Equal(35.5, live.FiveHour.UsedPercent, 1);
        Assert.Equal("64% left", live.FiveHour.ValueText);
        Assert.Equal("Resets in 2h 15m", live.FiveHour.ResetText);
        Assert.Equal("Weekly limit", live.Weekly.Label);
        Assert.Equal(62.0, live.Weekly.UsedPercent, 1);
        Assert.Equal("38% left", live.Weekly.ValueText);

        settings.ShowRemainingPercent = false;
        var afterPrimaryReset = now.AddHours(3);
        var updated = Assert.Single(provider.ReadSnapshots(afterPrimaryReset));
        Assert.Equal(0.0, updated.FiveHour.UsedPercent, 1);
        Assert.Equal("0%", updated.FiveHour.ValueText);
        Assert.Equal("Ready", updated.FiveHour.ResetText);
        Assert.Equal(62.0, updated.Weekly.UsedPercent, 1);
        Assert.Equal("62%", updated.Weekly.ValueText);
    }

    [Fact]
    public void FileAiStatusLineController_connects_backs_up_and_disconnects_claude_and_antigravity()
    {
        var claudeSettings = Path.Combine(tempDir, ".claude", "settings.json");
        var agySettings = Path.Combine(tempDir, ".gemini", "antigravity-cli", "settings.json");
        var fakeHook = Path.Combine(tempDir, "Isla.Hook.exe");
        File.WriteAllText(fakeHook, "stub");
        Directory.CreateDirectory(Path.GetDirectoryName(claudeSettings)!);
        File.WriteAllText(claudeSettings, "{\"theme\":\"dark\"}");

        var controller = new FileAiStatusLineController(claudeSettings, agySettings, () => fakeHook);

        Assert.False(controller.IsConnected("claude"));
        Assert.False(controller.IsConnected("antigravity"));

        Assert.True(controller.Connect("claude", out var claudeErr));
        Assert.Null(claudeErr);
        Assert.True(controller.IsConnected("claude"));
        Assert.True(File.Exists(claudeSettings + ".bak"));
        Assert.Equal("dark", JsonNode.Parse(File.ReadAllText(claudeSettings))!["theme"]!.GetValue<string>());

        Assert.True(controller.Connect("antigravity", out var agyErr));
        Assert.Null(agyErr);
        Assert.True(controller.IsConnected("antigravity"));
        Assert.True(File.Exists(agySettings));

        Assert.True(controller.Disconnect("claude", out var discErr));
        Assert.Null(discErr);
        Assert.False(controller.IsConnected("claude"));

        Assert.True(controller.Disconnect("antigravity", out var discAgyErr));
        Assert.Null(discAgyErr);
        Assert.False(controller.IsConnected("antigravity"));
    }

    [Fact]
    public async Task ProcessAiLimitsCliProber_runs_agy_models_with_cooldown_and_checks_claude_auth()
    {
        var controller = new FakeStatusLineController();
        controller.InstalledClis.Add("antigravity");
        controller.InstalledClis.Add("claude");
        controller.Connected.Add("antigravity");
        controller.Connected.Add("claude");

        var calls = new List<(string Exe, string Args)>();
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

        var prober = new ProcessAiLimitsCliProber(
            controller,
            runProcess: (exe, args, _, _) =>
            {
                calls.Add((exe, args));
                var stdout = args.Contains("auth status") ? "{\"loggedIn\":false}" : "gemini-4-neon-high";
                return Task.FromResult((0, stdout));
            },
            utcNow: () => now);

        // Antigravity probe invokes "models" silently.
        Assert.True(await prober.ProbeAsync("antigravity", force: false));
        Assert.Single(calls);
        Assert.Equal("models", calls[0].Args);

        // Second non-forced probe within cooldown is skipped.
        now = now.AddSeconds(30);
        Assert.False(await prober.ProbeAsync("antigravity", force: false));
        Assert.Single(calls);

        // Forced probe bypasses cooldown.
        Assert.True(await prober.ProbeAsync("antigravity", force: true));
        Assert.Equal(2, calls.Count);

        // Claude probe checks "auth status" and records logged-out state for StatusLineCacheUsageProvider hint.
        Assert.True(await prober.ProbeAsync("claude", force: true));
        Assert.Equal("auth status", calls[2].Args);
        Assert.False(prober.IsAuthLoggedIn("claude"));

        var cachePath = Path.Combine(tempDir, "empty-cache.json");
        var settings = new AiLimitsSettings();
        var claudeProvider = new StatusLineCacheUsageProvider(
            "claude",
            "Claude",
            () => settings,
            controller,
            cachePath,
            isAuthLoggedIn: prober.IsAuthLoggedIn);

        var snap = Assert.Single(claudeProvider.ReadSnapshots(now));
        Assert.Equal("Sign in: claude auth login", snap.StatusHint);
        Assert.Equal("Sign in", snap.ActionLabel);
        Assert.Equal(AiProviderActionKind.SignInCli, snap.ActionKind);

        // One-click SignInAsync runs `claude auth login` silently (opens browser) and returns true on exit 0.
        Assert.True(await prober.SignInAsync("claude"));
        Assert.Contains(calls, c => c.Args == "auth login");
    }

    // ---- Faster refresh: don't re-run `claude auth status` on every click ----

    private const string UsageScreen =
        "Current session\n12% used\nResets 5:20pm (Asia/Shanghai)\n" +
        "Current week (all models)\n100% used\nResets Dec 1, 3:59am (Asia/Shanghai)\n";

    private (ProcessAiLimitsCliProber Prober, List<string> AuthCalls, Func<int> UsageCalls) MakeClaudeProber(
        Func<DateTimeOffset> clock, Func<string> usageOutput)
    {
        var controller = new FakeStatusLineController();
        controller.InstalledClis.Add("claude");
        controller.Connected.Add("claude");
        var authCalls = new List<string>();
        var usageCalls = 0;
        var prober = new ProcessAiLimitsCliProber(
            controller,
            runProcess: (_, args, _, _) =>
            {
                authCalls.Add(args);
                return Task.FromResult((0, "{\"loggedIn\":true,\"subscriptionType\":\"pro\"}"));
            },
            runClaudeUsageConPty: (_, _, _) =>
            {
                usageCalls++;
                return Task.FromResult(usageOutput());
            },
            cachePath: Path.Combine(tempDir, $"cache-{Guid.NewGuid():N}.json"),
            utcNow: clock);
        return (prober, authCalls, () => usageCalls);
    }

    [Fact]
    public async Task Repeat_claude_refresh_skips_auth_status_when_already_signed_in()
    {
        var now = new DateTimeOffset(2026, 11, 29, 4, 20, 0, TimeSpan.Zero);
        var (prober, authCalls, usageCalls) = MakeClaudeProber(() => now, () => UsageScreen);

        Assert.True(await prober.ProbeAsync("claude", force: true));
        now = now.AddMinutes(1);
        Assert.True(await prober.ProbeAsync("claude", force: true));

        Assert.Single(authCalls);         // checked once, then remembered
        Assert.Equal(2, usageCalls());    // usage still read both times
        Assert.True(prober.IsAuthLoggedIn("claude"));
    }

    [Fact]
    public async Task Failed_usage_capture_rechecks_sign_in_next_time()
    {
        var now = new DateTimeOffset(2026, 11, 29, 4, 20, 0, TimeSpan.Zero);
        var output = UsageScreen;
        var (prober, authCalls, _) = MakeClaudeProber(() => now, () => output);

        await prober.ProbeAsync("claude", force: true);
        output = "Please run /login";      // e.g. the login expired
        await prober.ProbeAsync("claude", force: true);
        output = UsageScreen;
        await prober.ProbeAsync("claude", force: true);

        Assert.Equal(2, authCalls.Count); // the failed capture forced a fresh check
    }

    [Fact]
    public async Task Sign_in_is_rechecked_after_30_minutes()
    {
        var now = new DateTimeOffset(2026, 11, 29, 4, 20, 0, TimeSpan.Zero);
        var (prober, authCalls, _) = MakeClaudeProber(() => now, () => UsageScreen);

        await prober.ProbeAsync("claude", force: true);
        now = now.AddMinutes(31);
        await prober.ProbeAsync("claude", force: true);

        Assert.Equal(2, authCalls.Count);
    }

    [Fact]
    public void ClaudeUsageOutputParser_parses_real_conpty_usage_screen_with_timezone_and_redraws()
    {
        var now = new DateTimeOffset(2026, 11, 29, 4, 20, 0, TimeSpan.Zero); // 12:20pm Asia/Shanghai
        var rawOutput =
            "Claude Code v2.1.332\n" +
            "Opus 5.5 · Claude Pro\n" +
            "Settings Status Config Usage Stats\n" +
            "C rrent ses ion\n" +
            " 0% used\n" +
            " Resets 5:20pm (Asia/Shanghai)\n" +
            " Current week (all models) ████████████████ 100% used Resets Dec 1, 4am (Asia/Shanghai)\n" +
            "Refreshing usage…\n" +
            "Current week (all models) ████████████████ 100% used Resets Dec 1, 3:59am (Asia/Shanghai)\n";

        bool ok = ClaudeUsageOutputParser.TryParse(rawOutput, "Pro", now, out StatusLineLimitSnapshot? snapshot);

        Assert.True(ok);
        Assert.NotNull(snapshot);
        Assert.Equal("claude", snapshot.Agent);
        Assert.Equal("Pro", snapshot.ModelOrPlan);
        Assert.NotNull(snapshot.FiveHour);
        Assert.Equal(0.0, snapshot.FiveHour.UsedPercent, 2);
        // 5:20pm Asia/Shanghai (UTC+8) = 09:20 UTC on 2026-11-29.
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 9, 20, 0, TimeSpan.Zero), snapshot.FiveHour.ResetsAt);

        Assert.NotNull(snapshot.Weekly);
        Assert.Equal(100.0, snapshot.Weekly.UsedPercent, 2);
        // Dec 1, 3:59am Asia/Shanghai (UTC+8) = Nov 30, 19:59 UTC.
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 19, 59, 0, TimeSpan.Zero), snapshot.Weekly.ResetsAt);
    }

    [Fact]
    public async Task ProcessAiLimitsCliProber_probes_claude_usage_via_conpty_when_logged_in_and_writes_cache()
    {
        var cachePath = Path.Combine(tempDir, "claude-probed-cache.json");
        var controller = new FakeStatusLineController();
        controller.InstalledClis.Add("claude");
        controller.Connected.Add("claude");

        var now = new DateTimeOffset(2026, 11, 29, 4, 20, 0, TimeSpan.Zero);
        var conPtyCalled = false;

        var prober = new ProcessAiLimitsCliProber(
            controller,
            runProcess: (_, args, _, _) =>
                Task.FromResult((0, "{\"loggedIn\":true,\"subscriptionType\":\"pro\"}")),
            runClaudeUsageConPty: (_, _, _) =>
            {
                conPtyCalled = true;
                return Task.FromResult(
                    "Current session\n12% used\nResets 5:20pm (Asia/Shanghai)\n" +
                    "Current week (all models)\n100% used\nResets Dec 1, 3:59am (Asia/Shanghai)\n");
            },
            cachePath: cachePath,
            utcNow: () => now);

        Assert.True(await prober.ProbeAsync("claude", force: true));
        Assert.True(conPtyCalled);
        Assert.True(prober.IsAuthLoggedIn("claude"));

        var cached = AiLimitsCacheStore.ReadProvider(cachePath, "claude");
        Assert.NotNull(cached);
        Assert.Equal("Pro", cached.ModelOrPlan);
        Assert.Equal(12.0, cached.FiveHour!.UsedPercent, 2);
        Assert.Equal(100.0, cached.Weekly!.UsedPercent, 2);
    }
}
