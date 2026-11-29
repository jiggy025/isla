using System.Text.Json;
using Isla.Settings;

namespace Isla.Widgets.AiLimits;

/// <summary>
/// Reads local Claude Code session transcripts (<c>~/.claude/projects/**/*.jsonl</c>)
/// to aggregate exact Today and Week token usage against user-configured budgets.
/// Caches parsed per-file results by mtime and byte length so unchanged logs cost 0 ms.
/// </summary>
public sealed class ClaudeCodeUsageProvider : IAiUsageProvider
{
    private sealed record CachedEntry(DateTimeOffset Timestamp, string MessageKey, long Tokens);
    private sealed record CachedFile(DateTime LastWriteUtc, long Length, IReadOnlyList<CachedEntry> Entries);

    private readonly Func<AiLimitsSettings> getSettings;
    private readonly string projectsRoot;
    private readonly object cacheLock = new();
    private readonly Dictionary<string, CachedFile> fileCache = new(StringComparer.OrdinalIgnoreCase);

    public ClaudeCodeUsageProvider(Func<AiLimitsSettings> getSettings, string? projectsRoot = null)
    {
        this.getSettings = getSettings;
        this.projectsRoot = projectsRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude",
            "projects");
    }

    public string ProviderId => "claude";

    public IReadOnlyList<AiProviderSnapshot> ReadSnapshots(DateTimeOffset now)
    {
        var settings = getSettings();
        var dailyBudget = Math.Max(1L, settings.ClaudeDailyTokens);
        var weeklyBudget = Math.Max(1L, settings.ClaudeWeeklyTokens);
        var dayStart = AiUsageFormatting.DayStart(now);
        var weekStart = AiUsageFormatting.WeekStart(now);
        var nextDayReset = dayStart.AddDays(1) - now;
        var nextWeekReset = weekStart.AddDays(7) - now;

        var hasDir = Directory.Exists(projectsRoot);
        long dailyTokens = 0;
        long weeklyTokens = 0;

        if (hasDir)
        {
            var cutoffUtc = weekStart.UtcDateTime.AddDays(-1);
            var bestPerMessage = new Dictionary<string, (DateTimeOffset Timestamp, long Tokens)>(StringComparer.Ordinal);

            foreach (var file in EnumerateRecentJsonl(projectsRoot, cutoffUtc))
            {
                var entries = ReadFileCached(file);
                foreach (var entry in entries)
                {
                    if (entry.Timestamp < weekStart)
                    {
                        continue;
                    }

                    if (!bestPerMessage.TryGetValue(entry.MessageKey, out var existing)
                        || entry.Tokens > existing.Tokens)
                    {
                        bestPerMessage[entry.MessageKey] = (entry.Timestamp, entry.Tokens);
                    }
                }
            }

            foreach (var (ts, tokens) in bestPerMessage.Values)
            {
                if (ts >= weekStart)
                {
                    weeklyTokens += tokens;
                }
                if (ts >= dayStart)
                {
                    dailyTokens += tokens;
                }
            }
        }

        var dailyPct = dailyTokens * 100.0 / dailyBudget;
        var weeklyPct = weeklyTokens * 100.0 / weeklyBudget;

        var snapshot = new AiProviderSnapshot(
            ProviderId: ProviderId,
            DisplayName: "Claude Code",
            SourceLabel: "tokens",
            Primary: new UsageWindow(
                Label: "Today",
                Percent: dailyPct,
                SummaryText: $"{AiUsageFormatting.FormatTokens(dailyTokens)} / {AiUsageFormatting.FormatTokens(dailyBudget)}",
                ResetText: AiUsageFormatting.FormatCountdown(nextDayReset),
                WindowKey: AiUsageFormatting.DayKey(now)),
            Secondary: new UsageWindow(
                Label: "Week",
                Percent: weeklyPct,
                SummaryText: $"{AiUsageFormatting.FormatTokens(weeklyTokens)} / {AiUsageFormatting.FormatTokens(weeklyBudget)}",
                ResetText: AiUsageFormatting.FormatCountdown(nextWeekReset),
                WindowKey: AiUsageFormatting.WeekKey(now)),
            HasData: hasDir);

        return [snapshot];
    }

    private IReadOnlyList<CachedEntry> ReadFileCached(FileInfo file)
    {
        var path = file.FullName;
        var mtime = file.LastWriteTimeUtc;
        var length = file.Length;

        lock (cacheLock)
        {
            if (fileCache.TryGetValue(path, out var cached)
                && cached.LastWriteUtc == mtime
                && cached.Length == length)
            {
                return cached.Entries;
            }
        }

        var parsed = ParseJsonlFile(path);

        lock (cacheLock)
        {
            fileCache[path] = new CachedFile(mtime, length, parsed);
        }

        return parsed;
    }

    private static IReadOnlyList<CachedEntry> ParseJsonlFile(string path)
    {
        var results = new List<CachedEntry>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lineNo = 0;

            while (reader.ReadLine() is { } line)
            {
                lineNo++;
                if (line.Length == 0 || !line.Contains("\"usage\"", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    if (!root.TryGetProperty("type", out var typeEl)
                        || !string.Equals(typeEl.GetString(), "assistant", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (!root.TryGetProperty("timestamp", out var tsEl)
                        || !DateTimeOffset.TryParse(tsEl.GetString(), out var ts))
                    {
                        continue;
                    }
                    if (!root.TryGetProperty("message", out var msgEl) || msgEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    if (!msgEl.TryGetProperty("usage", out var usageEl) || usageEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var tokens = ReadLong(usageEl, "input_tokens")
                        + ReadLong(usageEl, "output_tokens")
                        + ReadLong(usageEl, "cache_creation_input_tokens")
                        + ReadLong(usageEl, "cache_read_input_tokens");
                    if (tokens <= 0)
                    {
                        continue;
                    }

                    var msgId = msgEl.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : null;
                    var key = !string.IsNullOrWhiteSpace(msgId) ? msgId! : $"{path}:{lineNo}";
                    results.Add(new CachedEntry(ts, key, tokens));
                }
                catch (JsonException)
                {
                    // Skip partial/malformed lines (e.g. mid-write by Claude Code).
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // File locked or removed concurrently.
        }

        return results;
    }

    private static IEnumerable<FileInfo> EnumerateRecentJsonl(string root, DateTime cutoffUtc)
    {
        IEnumerable<string> paths;
        try
        {
            paths = Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var path in paths)
        {
            FileInfo info;
            try
            {
                info = new FileInfo(path);
                if (!info.Exists || info.LastWriteTimeUtc < cutoffUtc)
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            yield return info;
        }
    }

    private static long ReadLong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v)
            ? Math.Max(0, v)
            : 0;
}
