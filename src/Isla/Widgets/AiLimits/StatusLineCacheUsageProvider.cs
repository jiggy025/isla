using Isla.Hook;
using Isla.Settings;

namespace Isla.Widgets.AiLimits;

/// <summary>
/// Reads cached real subscription limit snapshots written by <c>Isla.Hook.exe --statusline</c>
/// for Claude Code or Antigravity CLI, auto-resetting windows once <c>ResetsAt</c> passes.
/// </summary>
public sealed class StatusLineCacheUsageProvider : IAiUsageProvider
{
    private readonly string providerId;
    private readonly string displayName;
    private readonly Func<AiLimitsSettings> getSettings;
    private readonly IAiStatusLineController? statusLineController;
    private readonly string cachePath;
    private readonly Func<string, bool?>? isAuthLoggedIn;

    public StatusLineCacheUsageProvider(
        string providerId,
        string displayName,
        Func<AiLimitsSettings> getSettings,
        IAiStatusLineController? statusLineController = null,
        string? cachePath = null,
        Func<string, bool?>? isAuthLoggedIn = null)
    {
        this.providerId = providerId;
        this.displayName = displayName;
        this.getSettings = getSettings;
        this.statusLineController = statusLineController;
        this.cachePath = cachePath ?? AiLimitsCacheStore.DefaultCachePath;
        this.isAuthLoggedIn = isAuthLoggedIn;
    }

    public string ProviderId => providerId;

    public IReadOnlyList<AiProviderSnapshot> ReadSnapshots(DateTimeOffset now)
    {
        var showRemaining = (getSettings() ?? new AiLimitsSettings()).ShowRemainingPercent;
        var cached = AiLimitsCacheStore.ReadProvider(cachePath, providerId);

        if (cached is null)
        {
            string hint;
            string? actionLabel = null;
            var actionKind = AiProviderActionKind.None;

            if (statusLineController is not null && !statusLineController.IsCliInstalled(providerId))
            {
                hint = string.Equals(providerId, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase)
                    ? "Install agy CLI"
                    : "Install Claude Code CLI";
                actionLabel = "Install";
                actionKind = AiProviderActionKind.InstallCli;
            }
            else if (statusLineController?.IsConnected(providerId) == true)
            {
                if (string.Equals(providerId, HookFraming.DefaultAgent, StringComparison.OrdinalIgnoreCase)
                    && isAuthLoggedIn?.Invoke(providerId) == false)
                {
                    hint = "Sign in: claude auth login";
                    actionLabel = "Sign in";
                    actionKind = AiProviderActionKind.SignInCli;
                }
                else
                {
                    hint = "Waiting for CLI session";
                }
            }
            else
            {
                hint = "Connect in Settings";
                actionLabel = "Enable";
                actionKind = AiProviderActionKind.ConnectStatusLine;
            }

            return
            [
                new AiProviderSnapshot(
                    ProviderId: providerId,
                    DisplayName: displayName,
                    BadgeText: "",
                    FiveHour: EmptyWindow("5h limit", "5h", showRemaining),
                    Weekly: EmptyWindow("Weekly limit", "7d", showRemaining),
                    HasData: false,
                    StatusHint: hint,
                    ActionLabel: actionLabel,
                    ActionKind: actionKind),
            ];
        }

        var fiveHour = BuildWindow(cached.FiveHour, "5h limit", "5h", now, showRemaining);
        var weekly = BuildWindow(cached.Weekly, "Weekly limit", "7d", now, showRemaining);

        // Keep the last numbers on screen, but never pass old data off as current:
        // say when the CLI is signed out (it can't refresh) or the data is getting old.
        string? dataHint = null;
        string? dataActionLabel = null;
        var dataActionKind = AiProviderActionKind.None;
        var ageText = TimeAgo.Format(cached.UpdatedAt, now);
        if (string.Equals(providerId, HookFraming.DefaultAgent, StringComparison.OrdinalIgnoreCase)
            && isAuthLoggedIn?.Invoke(providerId) == false)
        {
            dataHint = $"Signed out · data from {ageText}";
            dataActionLabel = "Sign in";
            dataActionKind = AiProviderActionKind.SignInCli;
        }
        else if (now - cached.UpdatedAt > StaleAfter)
        {
            dataHint = $"From {ageText}";
        }

        return
        [
            new AiProviderSnapshot(
                ProviderId: providerId,
                DisplayName: displayName,
                BadgeText: cached.ModelOrPlan ?? "",
                FiveHour: fiveHour,
                Weekly: weekly,
                HasData: fiveHour.HasData || weekly.HasData,
                StatusHint: dataHint,
                ActionLabel: dataActionLabel,
                ActionKind: dataActionKind),
        ];
    }

    /// <summary>Cached limits older than this get a "From 3h ago" label on the card.</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromHours(1);

    private static UsageWindow EmptyWindow(string label, string keyPrefix, bool showRemaining) =>
        new(label, 0.0, "\u2014", "", $"{keyPrefix}:none", showRemaining, HasData: false);

    private static UsageWindow BuildWindow(
        StatusLineLimitWindow? window,
        string label,
        string keyPrefix,
        DateTimeOffset now,
        bool showRemaining)
    {
        if (window is null)
        {
            return EmptyWindow(label, keyPrefix, showRemaining);
        }

        var expired = window.ResetsAt.HasValue && now >= window.ResetsAt.Value;
        var effectiveUsed = expired ? 0.0 : Math.Clamp(window.UsedPercent, 0.0, 100.0);
        var valueText = AiUsageFormatting.FormatPercent(effectiveUsed, showRemaining);
        var resetText = expired
            ? "Ready"
            : AiUsageFormatting.FormatResetText(window.ResetsAt, now, effectiveUsed);
        var windowKey = window.ResetsAt.HasValue
            ? $"{keyPrefix}:{(expired ? "expired:" : "")}{window.ResetsAt.Value.ToUnixTimeSeconds()}"
            : $"{keyPrefix}:open";

        return new UsageWindow(
            Label: label,
            UsedPercent: effectiveUsed,
            ValueText: valueText,
            ResetText: resetText,
            WindowKey: windowKey,
            ShowRemaining: showRemaining,
            HasData: true);
    }
}
