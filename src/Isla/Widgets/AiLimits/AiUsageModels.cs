using System.Globalization;

namespace Isla.Widgets.AiLimits;

public enum UsageAlertLevel
{
    Normal,
    Warning,
    Reached,
}

/// <summary>One daily/5-hour or weekly/7-day usage window for a single AI provider.</summary>
public sealed record UsageWindow(
    string Label,
    double Percent,
    string SummaryText,
    string ResetText,
    string WindowKey)
{
    public UsageAlertLevel AlertLevel => Percent switch
    {
        >= 100.0 => UsageAlertLevel.Reached,
        >= 80.0 => UsageAlertLevel.Warning,
        _ => UsageAlertLevel.Normal,
    };

    public double FillFraction => Math.Clamp(Percent / 100.0, 0.0, 1.0);
}

/// <summary>Current usage snapshot for one AI provider shown in the AI Limits widget.</summary>
public sealed record AiProviderSnapshot(
    string ProviderId,
    string DisplayName,
    string SourceLabel,
    UsageWindow Primary,
    UsageWindow Secondary,
    bool HasData,
    bool SupportsManualIncrement = false);

/// <summary>Pluggable source of daily/weekly usage snapshots for one or more AI tools.</summary>
public interface IAiUsageProvider
{
    string ProviderId { get; }

    IReadOnlyList<AiProviderSnapshot> ReadSnapshots(DateTimeOffset now);
}

/// <summary>Shared date-window and human-readable formatting helpers for AI usage meters.</summary>
public static class AiUsageFormatting
{
    public static DateTimeOffset DayStart(DateTimeOffset now) =>
        new(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);

    public static DateTimeOffset WeekStart(DateTimeOffset now)
    {
        var daysSinceMonday = ((int)now.DayOfWeek + 6) % 7;
        return DayStart(now).AddDays(-daysSinceMonday);
    }

    public static string DayKey(DateTimeOffset now) =>
        DayStart(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string WeekKey(DateTimeOffset now)
    {
        var start = WeekStart(now);
        return $"W-{start:yyyy-MM-dd}";
    }

    public static string FormatTokens(long tokens)
    {
        if (tokens >= 1_000_000)
        {
            var m = tokens / 1_000_000.0;
            return m >= 10 ? $"{m:0.#}M" : $"{m:0.##}M";
        }
        if (tokens >= 1_000)
        {
            var k = tokens / 1_000.0;
            return k >= 100 ? $"{k:0}k" : $"{k:0.#}k";
        }
        return tokens.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatCountdown(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
        {
            return "ready";
        }
        if (remaining.TotalDays >= 1)
        {
            return $"resets {(int)remaining.TotalDays}d {remaining.Hours}h";
        }
        if (remaining.TotalHours >= 1)
        {
            return $"resets {(int)remaining.TotalHours}h {remaining.Minutes}m";
        }
        return $"resets {Math.Max(1, remaining.Minutes)}m";
    }
}
