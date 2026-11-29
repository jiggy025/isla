using Isla.Settings;
using Isla.Widgets.AiLimits;
using Isla.Widgets.Claude;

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

    [Fact]
    public void ClaudeCodeUsageProvider_deduplicates_message_ids_and_splits_day_vs_week()
    {
        var projectsDir = Path.Combine(tempDir, "claude-projects", "proj-a");
        Directory.CreateDirectory(projectsDir);

        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var todayTs = now.AddHours(-2).ToString("O");
        var earlierThisWeekTs = now.AddDays(-2).ToString("O");
        var lastWeekTs = now.AddDays(-10).ToString("O");

        var lines = new[]
        {
            "{\"type\":\"assistant\",\"timestamp\":\"" + todayTs + "\",\"message\":{\"id\":\"msg_1\",\"model\":\"claude-opus-5-5\",\"usage\":{\"input_tokens\":100,\"cache_creation_input_tokens\":0,\"cache_read_input_tokens\":1000,\"output_tokens\":50}}}",
            "{\"type\":\"assistant\",\"timestamp\":\"" + todayTs + "\",\"message\":{\"id\":\"msg_1\",\"model\":\"claude-opus-5-5\",\"usage\":{\"input_tokens\":200,\"cache_creation_input_tokens\":500,\"cache_read_input_tokens\":1000,\"output_tokens\":300}}}",
            "{\"type\":\"assistant\",\"timestamp\":\"" + earlierThisWeekTs + "\",\"message\":{\"id\":\"msg_2\",\"model\":\"claude-opus-5-5\",\"usage\":{\"input_tokens\":1000,\"cache_creation_input_tokens\":0,\"cache_read_input_tokens\":1500,\"output_tokens\":500}}}",
            "{\"type\":\"assistant\",\"timestamp\":\"" + lastWeekTs + "\",\"message\":{\"id\":\"msg_old\",\"model\":\"claude-opus-5-5\",\"usage\":{\"input_tokens\":99999,\"output_tokens\":99999}}}",
            "{\"type\":\"user\",\"timestamp\":\"2026-11-29T10:00:00Z\"}",
            "not valid json",
        };
        File.WriteAllLines(Path.Combine(projectsDir, "session.jsonl"), lines);

        var settings = new AiLimitsSettings { ClaudeDailyTokens = 10_000, ClaudeWeeklyTokens = 10_000 };
        var provider = new ClaudeCodeUsageProvider(() => settings, Path.Combine(tempDir, "claude-projects"));

        var snap = Assert.Single(provider.ReadSnapshots(now));
        Assert.Equal("claude", snap.ProviderId);
        Assert.True(snap.HasData);
        Assert.Equal(20.0, snap.Primary.Percent, 1);
        Assert.Equal(50.0, snap.Secondary.Percent, 1);
    }

    [Fact]
    public void CodexUsageProvider_reads_rate_limits_and_zeroes_expired_windows()
    {
        var sessionsDir = Path.Combine(tempDir, "codex-sessions", "2026", "11", "29");
        Directory.CreateDirectory(sessionsDir);

        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var primaryResetFuture = now.AddHours(2).AddMinutes(15).ToUnixTimeSeconds();
        var secondaryResetFuture = now.AddDays(3).ToUnixTimeSeconds();

        var line = "{\"timestamp\":\"" + now.ToString("O") + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":null,\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"used_percent\":35.5,\"window_minutes\":300,\"resets_at\":" + primaryResetFuture + "},\"secondary\":{\"used_percent\":62.0,\"window_minutes\":10080,\"resets_at\":" + secondaryResetFuture + "},\"plan_type\":\"plus\"}}}";
        File.WriteAllText(Path.Combine(sessionsDir, "rollout-1.jsonl"), line + "\n");

        var provider = new CodexUsageProvider(Path.Combine(tempDir, "codex-sessions"));

        var live = Assert.Single(provider.ReadSnapshots(now));
        Assert.Equal("codex", live.ProviderId);
        Assert.True(live.HasData);
        Assert.Equal(35.5, live.Primary.Percent, 1);
        Assert.Equal(62.0, live.Secondary.Percent, 1);
        Assert.Contains("2h", live.Primary.ResetText);

        var afterPrimaryReset = now.AddHours(3);
        var updated = Assert.Single(provider.ReadSnapshots(afterPrimaryReset));
        Assert.Equal(0.0, updated.Primary.Percent, 1);
        Assert.Equal(62.0, updated.Secondary.Percent, 1);
    }

    [Fact]
    public void HookActivityUsageProvider_persists_turns_supports_manual_and_custom_agents()
    {
        var storePath = Path.Combine(tempDir, "ai-usage.json");
        var settings = new AiLimitsSettings
        {
            AntigravityDailyTurns = 10,
            AntigravityWeeklyTurns = 50,
            CustomAgents = [new CustomAiLimitSetting { Key = "cursor", DisplayName = "Cursor", DailyTurns = 20, WeeklyTurns = 100 }],
        };

        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var provider = new HookActivityUsageProvider(storePath, () => settings);

        provider.RecordHookEvent(new ClaudeHookEvent("s1", "", "UserPromptSubmit", null, null, null, now.AddMinutes(-30), Agent: "antigravity"));
        provider.RecordHookEvent(new ClaudeHookEvent("s1", "", "PreToolUse", null, "read_file", null, now.AddMinutes(-29), Agent: "antigravity"));
        provider.IncrementManual("antigravity", now.AddMinutes(-5));
        provider.RecordHookEvent(new ClaudeHookEvent("c1", "", "UserPromptSubmit", null, null, null, now.AddMinutes(-10), Agent: "cursor"));

        var reloaded = new HookActivityUsageProvider(storePath, () => settings);
        var snapshots = reloaded.ReadSnapshots(now);

        Assert.Equal(2, snapshots.Count);
        var ag = snapshots.Single(s => s.ProviderId == "antigravity");
        Assert.True(ag.SupportsManualIncrement);
        Assert.Equal(20.0, ag.Primary.Percent, 1);
        Assert.Equal(4.0, ag.Secondary.Percent, 1);

        var cursor = snapshots.Single(s => s.ProviderId == "cursor");
        Assert.Equal(5.0, cursor.Primary.Percent, 1);
    }
}
