using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Isla.Hook;

namespace Isla.Tests;

public sealed class StatusLineLimitsTests : IDisposable
{
    private readonly string _tempDir;

    public StatusLineLimitsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "isla-statusline-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void TryParse_ClaudeOfficialRateLimits_ExtractsFiveHourWeeklyAndModel()
    {
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
        long fiveReset = now.AddHours(3).AddMinutes(18).ToUnixTimeSeconds();
        long weekReset = now.AddDays(4).AddHours(22).ToUnixTimeSeconds();
        string json =
            "{" +
            "\"model\":{\"display_name\":\"Claude Opus 4.7 (1M context)\"}," +
            "\"rate_limits\":{" +
            "\"five_hour\":{\"used_percentage\":45,\"resets_at\":" + fiveReset + "}," +
            "\"seven_day\":{\"used_percentage\":14,\"resets_at\":" + weekReset + "}" +
            "}}";

        bool ok = StatusLineParser.TryParse("claude", json, now, out StatusLineLimitSnapshot? snapshot);

        Assert.True(ok);
        Assert.NotNull(snapshot);
        Assert.Equal("claude", snapshot.Agent);
        Assert.Equal("Claude Opus 4.7 (1M context)", snapshot.ModelOrPlan);
        Assert.NotNull(snapshot.FiveHour);
        Assert.Equal(45.0, snapshot.FiveHour.UsedPercent, 2);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(fiveReset), snapshot.FiveHour.ResetsAt);
        Assert.NotNull(snapshot.Weekly);
        Assert.Equal(14.0, snapshot.Weekly.UsedPercent, 2);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(weekReset), snapshot.Weekly.ResetsAt);
        Assert.Equal(now, snapshot.UpdatedAt);
    }

    [Fact]
    public void TryParse_ClaudeZeroFiveHourWithoutResetAndFullWeekly_PreservesBoth()
    {
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
        long weekReset = new DateTimeOffset(2026, 12, 1, 4, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        string json =
            "{" +
            "\"plan_type\":\"Pro\"," +
            "\"rate_limits\":{" +
            "\"five_hour\":{\"used_percentage\":0}," +
            "\"seven_day\":{\"used_percentage\":100,\"resets_at\":" + weekReset + "}" +
            "}}";

        bool ok = StatusLineParser.TryParse("claude", json, now, out StatusLineLimitSnapshot? snapshot);

        Assert.True(ok);
        Assert.NotNull(snapshot);
        Assert.Equal("Pro", snapshot.ModelOrPlan);
        Assert.NotNull(snapshot.FiveHour);
        Assert.Equal(0.0, snapshot.FiveHour.UsedPercent, 2);
        Assert.Null(snapshot.FiveHour.ResetsAt);
        Assert.NotNull(snapshot.Weekly);
        Assert.Equal(100.0, snapshot.Weekly.UsedPercent, 2);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(weekReset), snapshot.Weekly.ResetsAt);
    }

    [Fact]
    public void TryParse_AntigravityQuota_RemainingFractionAndIsoAndSeconds_ConvertsToUsedPercent()
    {
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
        string json =
            "{" +
            "\"model\":{\"display_name\":\"Gemini Models\"}," +
            "\"quota\":{" +
            "\"five_hour\":{\"remaining_fraction\":0.64,\"reset_in_seconds\":11880}," +
            "\"weekly\":{\"remaining_fraction\":0.38,\"reset_time\":\"2026-12-04T08:00:00Z\"}" +
            "}}";

        bool ok = StatusLineParser.TryParse("antigravity", json, now, out StatusLineLimitSnapshot? snapshot);

        Assert.True(ok);
        Assert.NotNull(snapshot);
        Assert.Equal("antigravity", snapshot.Agent);
        Assert.Equal("Gemini Models", snapshot.ModelOrPlan);
        Assert.NotNull(snapshot.FiveHour);
        Assert.Equal(36.0, snapshot.FiveHour.UsedPercent, 2);
        Assert.Equal(now.AddSeconds(11880), snapshot.FiveHour.ResetsAt);
        Assert.NotNull(snapshot.Weekly);
        Assert.Equal(62.0, snapshot.Weekly.UsedPercent, 2);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero), snapshot.Weekly.ResetsAt);
    }

    [Fact]
    public void TryParse_AntigravityQuotaBucketsArray_ClassifiesByLabelAndDuration()
    {
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
        string json =
            "{" +
            "\"model\":{\"name\":\"Gemini 3 Pro\"}," +
            "\"quota\":{" +
            "\"buckets\":[" +
            "{\"label\":\"5h limit\",\"remaining_fraction\":0.70,\"reset_in_seconds\":7200}," +
            "{\"label\":\"Weekly limit\",\"remaining_fraction\":0.25,\"reset_time\":\"2026-12-03T10:00:00Z\"}" +
            "]}}";

        bool ok = StatusLineParser.TryParse("antigravity", json, now, out StatusLineLimitSnapshot? snapshot);

        Assert.True(ok);
        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot.FiveHour);
        Assert.Equal(30.0, snapshot.FiveHour.UsedPercent, 2);
        Assert.NotNull(snapshot.Weekly);
        Assert.Equal(75.0, snapshot.Weekly.UsedPercent, 2);
    }

    [Fact]
    public void TryParse_AntigravitySingleFlatQuota_ClassifiesByResetHorizon()
    {
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
        string shortTermJson = "{\"quota\":{\"remaining_fraction\":0.55,\"reset_in_seconds\":3600}}";
        string longTermJson = "{\"quota\":{\"remaining_fraction\":0.20,\"reset_time\":\"2026-12-03T10:00:00Z\"}}";

        Assert.True(StatusLineParser.TryParse("antigravity", shortTermJson, now, out var shortSnap));
        Assert.NotNull(shortSnap!.FiveHour);
        Assert.Equal(45.0, shortSnap.FiveHour.UsedPercent, 2);
        Assert.Null(shortSnap.Weekly);

        Assert.True(StatusLineParser.TryParse("antigravity", longTermJson, now, out var longSnap));
        Assert.Null(longSnap!.FiveHour);
        Assert.NotNull(longSnap.Weekly);
        Assert.Equal(80.0, longSnap.Weekly.UsedPercent, 2);
    }

    [Fact]
    public void TryParse_MalformedOrMissingLimits_ReturnsFalse()
    {
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

        Assert.False(StatusLineParser.TryParse("claude", "", now, out var s1));
        Assert.Null(s1);
        Assert.False(StatusLineParser.TryParse("claude", "{not json", now, out var s2));
        Assert.Null(s2);
        Assert.False(StatusLineParser.TryParse("claude", "{\"model\":{\"display_name\":\"Opus\"}}", now, out var s3));
        Assert.Null(s3);
    }

    [Fact]
    public void FormatStatusLineText_FormatsAvailableWindowsConcisely()
    {
        var now = DateTimeOffset.UtcNow;
        var both = new StatusLineLimitSnapshot(
            "claude",
            "Opus",
            new StatusLineLimitWindow(45.4, now.AddHours(2)),
            new StatusLineLimitWindow(13.6, now.AddDays(4)),
            now);
        var fiveOnly = new StatusLineLimitSnapshot(
            "antigravity",
            null,
            new StatusLineLimitWindow(36.0, now.AddHours(3)),
            null,
            now);

        Assert.Equal("5h 45% · 7d 14%", StatusLineParser.FormatStatusLineText(both));
        Assert.Equal("5h 36%", StatusLineParser.FormatStatusLineText(fiveOnly));
    }

    [Fact]
    public void AiLimitsCacheStore_UpsertPreservesSiblingProvidersAndRecoversFromCorruptFile()
    {
        string cachePath = Path.Combine(_tempDir, "ai-limits-cache.json");
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

        // Missing file -> empty.
        Assert.Empty(AiLimitsCacheStore.ReadAll(cachePath));

        // Corrupt file -> empty, and Upsert recovers.
        File.WriteAllText(cachePath, "{corrupt");
        Assert.Empty(AiLimitsCacheStore.ReadAll(cachePath));

        var claude = new StatusLineLimitSnapshot(
            "claude",
            "Claude Opus 4.7",
            new StatusLineLimitWindow(45, now.AddHours(3)),
            new StatusLineLimitWindow(14, now.AddDays(4)),
            now);
        var agy = new StatusLineLimitSnapshot(
            "antigravity",
            "Gemini Models",
            new StatusLineLimitWindow(36, now.AddHours(3).AddMinutes(18)),
            new StatusLineLimitWindow(62, now.AddDays(4).AddHours(22)),
            now);

        AiLimitsCacheStore.Upsert(cachePath, claude);
        AiLimitsCacheStore.Upsert(cachePath, agy);

        var loadedClaude = AiLimitsCacheStore.ReadProvider(cachePath, "claude");
        var loadedAgy = AiLimitsCacheStore.ReadProvider(cachePath, "antigravity");

        Assert.NotNull(loadedClaude);
        Assert.Equal(45, loadedClaude.FiveHour!.UsedPercent, 2);
        Assert.Equal("Claude Opus 4.7", loadedClaude.ModelOrPlan);

        Assert.NotNull(loadedAgy);
        Assert.Equal(62, loadedAgy.Weekly!.UsedPercent, 2);
        Assert.Equal("Gemini Models", loadedAgy.ModelOrPlan);
    }

    [Fact]
    public void StatusLineMerger_Claude_MergeIsIdempotentPreservesSiblingsAndSafeRemoves()
    {
        string existing = "{\"theme\":\"dark\",\"hooks\":{\"Stop\":[]}}";
        string hookExe = @"C:\Program Files\Isla\Isla.Hook.exe";

        string merged = StatusLineMerger.MergeClaude(existing, hookExe);
        string mergedAgain = StatusLineMerger.MergeClaude(merged, hookExe);

        Assert.Equal(merged, mergedAgain);
        Assert.True(StatusLineMerger.IsClaudeInstalled(merged));

        var root = JsonNode.Parse(merged)!.AsObject();
        Assert.Equal("dark", root["theme"]!.GetValue<string>());
        Assert.NotNull(root["hooks"]);
        var statusLine = root["statusLine"]!.AsObject();
        Assert.Equal("command", statusLine["type"]!.GetValue<string>());
        Assert.Equal("\"C:/Program Files/Isla/Isla.Hook.exe\" --statusline --agent claude", statusLine["command"]!.GetValue<string>());

        string removed = StatusLineMerger.RemoveClaude(merged);
        Assert.False(StatusLineMerger.IsClaudeInstalled(removed));
        var removedRoot = JsonNode.Parse(removed)!.AsObject();
        Assert.Null(removedRoot["statusLine"]);
        Assert.Equal("dark", removedRoot["theme"]!.GetValue<string>());

        // Non-Isla custom statusLine is not falsely flagged or removed.
        string custom = "{\"statusLine\":{\"type\":\"command\",\"command\":\"python my-status.py\"}}";
        Assert.False(StatusLineMerger.IsClaudeInstalled(custom));
        string afterRemoveCustom = StatusLineMerger.RemoveClaude(custom);
        Assert.Equal("python my-status.py", JsonNode.Parse(afterRemoveCustom)!["statusLine"]!["command"]!.GetValue<string>());
    }

    [Fact]
    public void StatusLineMerger_DetectsAgentFromArgumentsNotExecutableDirectoryPath()
    {
        // Regression: executable path containing "antigravity" must not make Claude detection return false.
        string claudeUnderAgyDir = StatusLineMerger.MergeClaude("{}", @"E:\antigravity\isla\bin\Release\Isla.Hook.exe");
        Assert.True(StatusLineMerger.IsClaudeInstalled(claudeUnderAgyDir));
        Assert.False(StatusLineMerger.IsAntigravityInstalled(claudeUnderAgyDir));

        string agyUnderClaudeDir = StatusLineMerger.MergeAntigravity("{}", @"E:\claude\My Tools\Isla.Hook.exe");
        Assert.True(StatusLineMerger.IsAntigravityInstalled(agyUnderClaudeDir));
        Assert.False(StatusLineMerger.IsClaudeInstalled(agyUnderClaudeDir));
    }

    [Fact]
    public void StatusLineMerger_Antigravity_SetsEnabledTrueAndSafeRemoves()
    {
        string existing = "{\"model\":\"gemini-3-pro\"}";
        string hookExe = @"C:\Isla\Isla.Hook.exe";

        string merged = StatusLineMerger.MergeAntigravity(existing, hookExe);
        Assert.True(StatusLineMerger.IsAntigravityInstalled(merged));

        var root = JsonNode.Parse(merged)!.AsObject();
        Assert.Equal("gemini-3-pro", root["model"]!.GetValue<string>());
        var statusLine = root["statusLine"]!.AsObject();
        Assert.Equal("command", statusLine["type"]!.GetValue<string>());
        Assert.Equal("C:/Isla/Isla.Hook.exe --statusline --agent antigravity", statusLine["command"]!.GetValue<string>());
        Assert.True(statusLine["enabled"]!.GetValue<bool>());

        // Disabled statusLine reports not installed.
        statusLine["enabled"] = false;
        Assert.False(StatusLineMerger.IsAntigravityInstalled(root.ToJsonString()));

        string removed = StatusLineMerger.RemoveAntigravity(merged);
        Assert.False(StatusLineMerger.IsAntigravityInstalled(removed));
        Assert.Null(JsonNode.Parse(removed)!["statusLine"]);
    }

    [Fact]
    public void HookFraming_BuildRateLimitsUpdatedPipeLine_WritesExpectedCompactFrame()
    {
        var now = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
        string line = HookFraming.BuildRateLimitsUpdatedPipeLine("antigravity", now);

        Assert.DoesNotContain("\n", line);
        using var doc = JsonDocument.Parse(line);
        Assert.Equal("antigravity", doc.RootElement.GetProperty("agent").GetString());
        Assert.Equal("RateLimitsUpdated", doc.RootElement.GetProperty("hook_event_name").GetString());
        Assert.Equal(now.ToUnixTimeMilliseconds(), doc.RootElement.GetProperty("ts").GetInt64());
    }

    [Fact]
    public async Task ProgramRunMain_StatusLine_WritesCachePingsPipePrintsSummaryAndExitsZero()
    {
        string cachePath = Path.Combine(_tempDir, "cache.json");
        string pipeName = "isla-statusline-test-" + Guid.NewGuid().ToString("N");
        string? receivedLine = null;

        using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.In,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        var readTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server, Encoding.UTF8);
            receivedLine = await reader.ReadLineAsync();
        });

        string payload =
            "{" +
            "\"model\":{\"display_name\":\"Claude Sonnet 4.6\"}," +
            "\"rate_limits\":{" +
            "\"five_hour\":{\"used_percentage\":45,\"resets_at\":1795950000}," +
            "\"seven_day\":{\"used_percentage\":14,\"resets_at\":1796300000}" +
            "}}";
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exitCode = Program.RunMain(
            ["--statusline", "--agent", "claude", "--cache", cachePath, "--pipe", pipeName],
            isInputRedirected: true,
            () => new MemoryStream(Encoding.UTF8.GetBytes(payload)),
            stdout,
            stderr);

        await readTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exitCode);
        Assert.Equal("5h 45% · 7d 14%", stdout.ToString().Trim());
        Assert.Equal("", stderr.ToString());

        var cached = AiLimitsCacheStore.ReadProvider(cachePath, "claude");
        Assert.NotNull(cached);
        Assert.Equal(45.0, cached.FiveHour!.UsedPercent, 2);
        Assert.Equal(14.0, cached.Weekly!.UsedPercent, 2);

        Assert.NotNull(receivedLine);
        using var doc = JsonDocument.Parse(receivedLine!);
        Assert.Equal("claude", doc.RootElement.GetProperty("agent").GetString());
        Assert.Equal("RateLimitsUpdated", doc.RootElement.GetProperty("hook_event_name").GetString());
    }

    [Fact]
    public void ProgramRunMain_StatusLine_FailsOpenOnBadInputOrNonRedirectedStdin()
    {
        string cachePath = Path.Combine(_tempDir, "failopen.json");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exit1 = Program.RunMain(
            ["--statusline", "--agent", "antigravity", "--cache", cachePath],
            isInputRedirected: true,
            () => new MemoryStream(Encoding.UTF8.GetBytes("{invalid")),
            stdout,
            stderr);

        int exit2 = Program.RunMain(
            ["--statusline", "--agent", "claude", "--cache", cachePath],
            isInputRedirected: false,
            () => Stream.Null,
            stdout,
            stderr);

        Assert.Equal(0, exit1);
        Assert.Equal(0, exit2);
        Assert.False(File.Exists(cachePath));
    }
}
