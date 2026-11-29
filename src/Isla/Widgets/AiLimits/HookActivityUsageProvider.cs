using System.Text.Json;
using Isla.Settings;
using Isla.Widgets.Claude;
using Isla.Widgets.General;

namespace Isla.Widgets.AiLimits;

/// <summary>
/// Tracks persisted daily and weekly prompt/turn counts for Antigravity and any
/// custom AI agents from Isla hook events or quick manual +1 increments.
/// Stored in <c>%APPDATA%\Isla\ai-usage.json</c> and automatically pruned to 10 days.
/// </summary>
public sealed class HookActivityUsageProvider : IAiUsageProvider
{
    private const int RetentionDays = 10;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private sealed class UsageStoreData
    {
        public Dictionary<string, List<long>> TurnsByAgentUtcMs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly string storeFilePath;
    private readonly Func<AiLimitsSettings> getSettings;
    private readonly object gate = new();
    private readonly Dictionary<string, List<long>> turnsByAgent = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> promptedSessions = new(StringComparer.OrdinalIgnoreCase);

    public HookActivityUsageProvider(string storeFilePath, Func<AiLimitsSettings> getSettings)
    {
        this.storeFilePath = storeFilePath;
        this.getSettings = getSettings;
        LoadFromDisk();
    }

    public string ProviderId => "hooks";

    public void RecordHookEvent(ClaudeHookEvent evt)
    {
        var key = AppTileMatcher.CanonicalKey(evt.Agent);
        if (string.IsNullOrWhiteSpace(key) || key is "claude" or "codex")
        {
            return; // Claude and Codex have dedicated local log providers
        }

        var sessionKey = $"{key}:{evt.SessionId}";
        var shouldCount = false;

        lock (gate)
        {
            if (string.Equals(evt.EventName, "UserPromptSubmit", StringComparison.Ordinal))
            {
                promptedSessions.Add(sessionKey);
                shouldCount = true;
            }
            else if (string.Equals(evt.EventName, "Stop", StringComparison.Ordinal))
            {
                // Standalone Stop (e.g. --notify --status done) counts as one turn if no UserPromptSubmit preceded it.
                shouldCount = !promptedSessions.Remove(sessionKey);
            }
            else if (string.Equals(evt.EventName, "SessionEnd", StringComparison.Ordinal))
            {
                promptedSessions.Remove(sessionKey);
            }

            if (shouldCount)
            {
                AddTurnLocked(key, evt.Timestamp);
            }
        }
    }

    public void IncrementManual(string agentKey, DateTimeOffset now)
    {
        var key = AppTileMatcher.CanonicalKey(agentKey);
        if (key.Length == 0)
        {
            return;
        }

        lock (gate)
        {
            AddTurnLocked(key, now);
        }
    }

    public void DecrementManual(string agentKey, DateTimeOffset now)
    {
        var key = AppTileMatcher.CanonicalKey(agentKey);
        if (key.Length == 0)
        {
            return;
        }

        lock (gate)
        {
            if (turnsByAgent.TryGetValue(key, out var list) && list.Count > 0)
            {
                list.RemoveAt(list.Count - 1);
                PruneAndSaveLocked(now);
            }
        }
    }

    public IReadOnlyList<AiProviderSnapshot> ReadSnapshots(DateTimeOffset now)
    {
        var settings = getSettings();
        var dayStartMs = AiUsageFormatting.DayStart(now).ToUnixTimeMilliseconds();
        var weekStartMs = AiUsageFormatting.WeekStart(now).ToUnixTimeMilliseconds();
        var nextDayReset = AiUsageFormatting.DayStart(now).AddDays(1) - now;
        var nextWeekReset = AiUsageFormatting.WeekStart(now).AddDays(7) - now;
        var dayKey = AiUsageFormatting.DayKey(now);
        var weekKey = AiUsageFormatting.WeekKey(now);

        var targets = new List<(string Key, string DisplayName, int DailyCap, int WeeklyCap)>
        {
            ("antigravity", "Antigravity", Math.Max(1, settings.AntigravityDailyTurns), Math.Max(1, settings.AntigravityWeeklyTurns)),
        };

        foreach (var custom in settings.CustomAgents ?? [])
        {
            if (string.IsNullOrWhiteSpace(custom.Key))
            {
                continue;
            }
            targets.Add((custom.Key, custom.DisplayName, Math.Max(1, custom.DailyTurns), Math.Max(1, custom.WeeklyTurns)));
        }

        var result = new List<AiProviderSnapshot>(targets.Count);
        lock (gate)
        {
            foreach (var (key, displayName, dailyCap, weeklyCap) in targets)
            {
                var dailyCount = 0;
                var weeklyCount = 0;

                if (turnsByAgent.TryGetValue(key, out var timestamps))
                {
                    foreach (var tsMs in timestamps)
                    {
                        if (tsMs >= weekStartMs)
                        {
                            weeklyCount++;
                            if (tsMs >= dayStartMs)
                            {
                                dailyCount++;
                            }
                        }
                    }
                }

                result.Add(new AiProviderSnapshot(
                    ProviderId: key,
                    DisplayName: displayName,
                    SourceLabel: "turns",
                    Primary: new UsageWindow(
                        Label: "Today",
                        Percent: dailyCount * 100.0 / dailyCap,
                        SummaryText: $"{dailyCount} / {dailyCap}",
                        ResetText: AiUsageFormatting.FormatCountdown(nextDayReset),
                        WindowKey: dayKey),
                    Secondary: new UsageWindow(
                        Label: "Week",
                        Percent: weeklyCount * 100.0 / weeklyCap,
                        SummaryText: $"{weeklyCount} / {weeklyCap}",
                        ResetText: AiUsageFormatting.FormatCountdown(nextWeekReset),
                        WindowKey: weekKey),
                    HasData: true,
                    SupportsManualIncrement: true));
            }
        }

        return result;
    }

    private void AddTurnLocked(string key, DateTimeOffset timestamp)
    {
        if (!turnsByAgent.TryGetValue(key, out var list))
        {
            list = [];
            turnsByAgent[key] = list;
        }
        list.Add(timestamp.ToUnixTimeMilliseconds());
        PruneAndSaveLocked(timestamp);
    }

    private void PruneAndSaveLocked(DateTimeOffset referenceNow)
    {
        var cutoffMs = referenceNow.AddDays(-RetentionDays).ToUnixTimeMilliseconds();
        foreach (var list in turnsByAgent.Values)
        {
            list.RemoveAll(ts => ts < cutoffMs);
        }

        try
        {
            var dir = Path.GetDirectoryName(storeFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var payload = new UsageStoreData { TurnsByAgentUtcMs = new Dictionary<string, List<long>>(turnsByAgent, StringComparer.OrdinalIgnoreCase) };
            File.WriteAllText(storeFilePath, JsonSerializer.Serialize(payload, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void LoadFromDisk()
    {
        if (!File.Exists(storeFilePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(storeFilePath);
            var parsed = JsonSerializer.Deserialize<UsageStoreData>(json, JsonOptions);
            if (parsed?.TurnsByAgentUtcMs is null)
            {
                return;
            }

            lock (gate)
            {
                turnsByAgent.Clear();
                foreach (var (key, list) in parsed.TurnsByAgentUtcMs)
                {
                    if (!string.IsNullOrWhiteSpace(key) && list is not null)
                    {
                        turnsByAgent[key] = [.. list];
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }
}
