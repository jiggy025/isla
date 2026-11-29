using System.Globalization;

namespace Isla.Widgets.AiLimits;

public enum UsageAlertLevel
{
    Normal,
    Warning,
    Reached,
}

public enum AiProviderActionKind
{
    None,
    InstallCli,
    ConnectStatusLine,
    SignInCli,
}

/// <summary>One 5-hour or weekly subscription rate-limit window for a single AI provider.</summary>
public sealed record UsageWindow(
    string Label,
    double UsedPercent,
    string ValueText,
    string ResetText,
    string WindowKey,
    bool ShowRemaining = true,
    bool HasData = true)
{
    public double RemainingPercent => Math.Clamp(100.0 - UsedPercent, 0.0, 100.0);

    public UsageAlertLevel AlertLevel => !HasData
        ? UsageAlertLevel.Normal
        : UsedPercent switch
        {
            >= 100.0 => UsageAlertLevel.Reached,
            >= 80.0 => UsageAlertLevel.Warning,
            _ => UsageAlertLevel.Normal,
        };

    public double FillFraction => !HasData
        ? 0.0
        : Math.Clamp((ShowRemaining ? RemainingPercent : UsedPercent) / 100.0, 0.0, 1.0);
}

/// <summary>Current subscription limit snapshot for one AI provider shown in the AI Limits widget.</summary>
public sealed record AiProviderSnapshot(
    string ProviderId,
    string DisplayName,
    string BadgeText,
    UsageWindow FiveHour,
    UsageWindow Weekly,
    bool HasData,
    string? StatusHint = null,
    string? ActionLabel = null,
    AiProviderActionKind ActionKind = AiProviderActionKind.None);

/// <summary>Pluggable source of real subscription limit snapshots for one or more AI tools.</summary>
public interface IAiUsageProvider
{
    string ProviderId { get; }

    IReadOnlyList<AiProviderSnapshot> ReadSnapshots(DateTimeOffset now);
}

/// <summary>Shared formatting helpers for subscription rate-limit windows.</summary>
public static class AiUsageFormatting
{
    public static string FormatPercent(double usedPercent, bool showRemaining)
    {
        var clampedUsed = Math.Clamp(usedPercent, 0.0, 100.0);
        if (showRemaining)
        {
            var remaining = Math.Round(100.0 - clampedUsed);
            return $"{remaining:0}% left";
        }

        return $"{Math.Round(clampedUsed):0}%";
    }

    public static string FormatResetText(DateTimeOffset? resetsAt, DateTimeOffset now, double usedPercent)
    {
        if (resetsAt is null)
        {
            return usedPercent <= 0.0 ? "Starts with your first message" : "";
        }

        if (now >= resetsAt.Value)
        {
            return "Ready";
        }

        return FormatCountdown(resetsAt.Value - now);
    }

    public static string FormatCountdown(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
        {
            return "Ready";
        }

        if (remaining.TotalDays >= 1)
        {
            var days = (int)remaining.TotalDays;
            return remaining.Hours > 0
                ? $"Resets in {days}d {remaining.Hours}h"
                : $"Resets in {days}d";
        }

        if (remaining.TotalHours >= 1)
        {
            var hours = (int)remaining.TotalHours;
            return remaining.Minutes > 0
                ? $"Resets in {hours}h {remaining.Minutes}m"
                : $"Resets in {hours}h";
        }

        return $"Resets in {Math.Max(1, remaining.Minutes)}m";
    }

    public static string CapitalizeLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        var trimmed = raw.Trim();
        return char.ToUpper(trimmed[0], CultureInfo.InvariantCulture) + trimmed[1..];
    }
}
