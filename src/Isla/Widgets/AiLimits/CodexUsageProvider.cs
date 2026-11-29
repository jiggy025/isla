using System.Text.Json;

namespace Isla.Widgets.AiLimits;

/// <summary>
/// Reads Codex local session logs (<c>~/.codex/sessions/**/*.jsonl</c>) for server-reported
/// 5-hour (<c>primary</c>) and 7-day (<c>secondary</c>) rate-limit percentages and reset timestamps.
/// Automatically reports 0% for windows whose <c>resets_at</c> has already passed.
/// </summary>
public sealed class CodexUsageProvider : IAiUsageProvider
{
    private sealed record RateWindowData(double UsedPercent, int WindowMinutes, long ResetsAtUnix);
    private sealed record CodexRateLimitSample(DateTimeOffset RecordedAt, RateWindowData? Primary, RateWindowData? Secondary, string? PlanType);
    private sealed record CachedFile(DateTime LastWriteUtc, long Length, CodexRateLimitSample? Latest);

    private readonly string sessionsRoot;
    private readonly object cacheLock = new();
    private readonly Dictionary<string, CachedFile> fileCache = new(StringComparer.OrdinalIgnoreCase);

    public CodexUsageProvider(string? sessionsRoot = null)
    {
        this.sessionsRoot = sessionsRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".codex",
            "sessions");
    }

    public string ProviderId => "codex";

    public IReadOnlyList<AiProviderSnapshot> ReadSnapshots(DateTimeOffset now)
    {
        var hasDir = Directory.Exists(sessionsRoot);
        CodexRateLimitSample? newest = null;

        if (hasDir)
        {
            foreach (var file in EnumerateRecentFiles(sessionsRoot))
            {
                var sample = ReadLatestSampleCached(file);
                if (sample is not null && (newest is null || sample.RecordedAt > newest.RecordedAt))
                {
                    newest = sample;
                    // Files are sorted newest-first; once we have a fresh sample from the newest file, keep checking only files newer than RecordedAt.
                    break;
                }
            }
        }

        var primary = BuildWindow(newest?.Primary, defaultLabel: "5h", now);
        var secondary = BuildWindow(newest?.Secondary, defaultLabel: "7d", now);
        var planSuffix = !string.IsNullOrWhiteSpace(newest?.PlanType) ? $" · {newest!.PlanType}" : "";

        return
        [
            new AiProviderSnapshot(
                ProviderId: ProviderId,
                DisplayName: "Codex",
                SourceLabel: $"5h / 7d{planSuffix}",
                Primary: primary,
                Secondary: secondary,
                HasData: newest is not null),
        ];
    }

    private static UsageWindow BuildWindow(RateWindowData? data, string defaultLabel, DateTimeOffset now)
    {
        if (data is null)
        {
            return new UsageWindow(defaultLabel, 0, "0%", "no data", $"{defaultLabel}:none");
        }

        var label = data.WindowMinutes switch
        {
            >= 1440 => $"{Math.Max(1, data.WindowMinutes / 1440)}d",
            >= 60 => $"{Math.Max(1, data.WindowMinutes / 60)}h",
            > 0 => $"{data.WindowMinutes}m",
            _ => defaultLabel,
        };

        var resetAt = DateTimeOffset.FromUnixTimeSeconds(data.ResetsAtUnix);
        var expired = now >= resetAt;
        var pct = expired ? 0.0 : Math.Max(0.0, data.UsedPercent);
        var resetText = expired ? "ready" : AiUsageFormatting.FormatCountdown(resetAt - now);
        var key = expired ? $"{label}:expired:{data.ResetsAtUnix}" : $"{label}:{data.ResetsAtUnix}";

        return new UsageWindow(label, pct, $"{pct:0.#}%", resetText, key);
    }

    private CodexRateLimitSample? ReadLatestSampleCached(FileInfo file)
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
                return cached.Latest;
            }
        }

        var parsed = ParseLatestSample(path, file.LastWriteTimeUtc);

        lock (cacheLock)
        {
            fileCache[path] = new CachedFile(mtime, length, parsed);
        }

        return parsed;
    }

    private static CodexRateLimitSample? ParseLatestSample(string path, DateTime fallbackUtc)
    {
        CodexRateLimitSample? latest = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);

            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || !line.Contains("\"rate_limits\"", StringComparison.Ordinal))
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

                    if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    if (!payload.TryGetProperty("rate_limits", out var limits) || limits.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var ts = root.TryGetProperty("timestamp", out var tsEl) && DateTimeOffset.TryParse(tsEl.GetString(), out var parsedTs)
                        ? parsedTs
                        : new DateTimeOffset(DateTime.SpecifyKind(fallbackUtc, DateTimeKind.Utc));

                    var primary = ParseRateWindow(limits, "primary");
                    var secondary = ParseRateWindow(limits, "secondary");
                    if (primary is null && secondary is null)
                    {
                        continue;
                    }

                    var planType = limits.TryGetProperty("plan_type", out var planEl) && planEl.ValueKind == JsonValueKind.String
                        ? planEl.GetString()
                        : null;

                    if (latest is null || ts >= latest.RecordedAt)
                    {
                        latest = new CodexRateLimitSample(ts, primary, secondary, planType);
                    }
                }
                catch (JsonException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return latest;
    }

    private static RateWindowData? ParseRateWindow(JsonElement limits, string propName)
    {
        if (!limits.TryGetProperty(propName, out var win) || win.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (!win.TryGetProperty("used_percent", out var pctEl) || !pctEl.TryGetDouble(out var pct))
        {
            return null;
        }
        var minutes = win.TryGetProperty("window_minutes", out var minEl) && minEl.TryGetInt32(out var m) ? m : 0;
        var resetsAt = win.TryGetProperty("resets_at", out var resetEl) && resetEl.TryGetInt64(out var r) ? r : 0;
        return new RateWindowData(pct, minutes, resetsAt);
    }

    private static IEnumerable<FileInfo> EnumerateRecentFiles(string root)
    {
        var files = new List<FileInfo>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists)
                    {
                        files.Add(info);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        return files.Take(20);
    }
}
