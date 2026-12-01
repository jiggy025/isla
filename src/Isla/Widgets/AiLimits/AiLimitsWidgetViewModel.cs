using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Settings;
using Isla.Widgets.ClockBattery;

namespace Isla.Widgets.AiLimits;

/// <summary>Compact alert info displayed in the 340x64 peek card when an AI hits 80% or 100% used.</summary>
public sealed record AiLimitPeekInfo(
    string ProviderName,
    string Headline,
    string Detail,
    UsageAlertLevel AlertLevel)
{
    public bool IsReached => AlertLevel == UsageAlertLevel.Reached;
    public bool IsWarning => AlertLevel == UsageAlertLevel.Warning;
}

/// <summary>One observable provider card inside <c>AiLimitsExpandedView</c>.</summary>
public sealed class AiProviderRowViewModel : ObservableObject
{
    public AiProviderRowViewModel(AiProviderSnapshot snapshot) => Update(snapshot);

    public string ProviderId { get; private set; } = "";

    private string displayName = "";
    public string DisplayName { get => displayName; private set => SetProperty(ref displayName, value); }

    private string badgeText = "";
    public string BadgeText
    {
        get => badgeText;
        private set
        {
            if (SetProperty(ref badgeText, value))
            {
                OnPropertyChanged(nameof(HasBadge));
            }
        }
    }

    public bool HasBadge => !string.IsNullOrWhiteSpace(BadgeText);

    private bool hasData;
    public bool HasData { get => hasData; private set => SetProperty(ref hasData, value); }

    private string? statusHint;
    public string? StatusHint
    {
        get => statusHint;
        private set
        {
            if (SetProperty(ref statusHint, value))
            {
                OnPropertyChanged(nameof(HasStatusHint));
                OnPropertyChanged(nameof(ShowPlainHint));
            }
        }
    }

    public bool HasStatusHint => !string.IsNullOrWhiteSpace(StatusHint);

    private string? actionLabel;
    public string? ActionLabel
    {
        get => actionLabel;
        private set
        {
            if (SetProperty(ref actionLabel, value))
            {
                OnPropertyChanged(nameof(HasAction));
                OnPropertyChanged(nameof(ShowPlainHint));
            }
        }
    }

    private AiProviderActionKind actionKind;
    public AiProviderActionKind ActionKind
    {
        get => actionKind;
        private set
        {
            if (SetProperty(ref actionKind, value))
            {
                OnPropertyChanged(nameof(HasAction));
                OnPropertyChanged(nameof(ShowPlainHint));
            }
        }
    }

    public bool HasAction => ActionKind != AiProviderActionKind.None && !string.IsNullOrWhiteSpace(ActionLabel);
    public bool ShowPlainHint => HasStatusHint && !HasAction;

    private string fiveHourLabel = "5h limit";
    public string FiveHourLabel { get => fiveHourLabel; private set => SetProperty(ref fiveHourLabel, value); }

    private double fiveHourUsedPercent;
    public double FiveHourUsedPercent { get => fiveHourUsedPercent; private set => SetProperty(ref fiveHourUsedPercent, value); }

    private double fiveHourFillFraction;
    public double FiveHourFillFraction { get => fiveHourFillFraction; private set => SetProperty(ref fiveHourFillFraction, value); }

    private string fiveHourValueText = "";
    public string FiveHourValueText { get => fiveHourValueText; private set => SetProperty(ref fiveHourValueText, value); }

    private string fiveHourResetText = "";
    public string FiveHourResetText { get => fiveHourResetText; private set => SetProperty(ref fiveHourResetText, value); }

    private UsageAlertLevel fiveHourAlertLevel;
    public UsageAlertLevel FiveHourAlertLevel { get => fiveHourAlertLevel; private set => SetProperty(ref fiveHourAlertLevel, value); }

    private bool hasFiveHourData;
    public bool HasFiveHourData { get => hasFiveHourData; private set => SetProperty(ref hasFiveHourData, value); }

    private string weeklyLabel = "Weekly limit";
    public string WeeklyLabel { get => weeklyLabel; private set => SetProperty(ref weeklyLabel, value); }

    private double weeklyUsedPercent;
    public double WeeklyUsedPercent { get => weeklyUsedPercent; private set => SetProperty(ref weeklyUsedPercent, value); }

    private double weeklyFillFraction;
    public double WeeklyFillFraction { get => weeklyFillFraction; private set => SetProperty(ref weeklyFillFraction, value); }

    private string weeklyValueText = "";
    public string WeeklyValueText { get => weeklyValueText; private set => SetProperty(ref weeklyValueText, value); }

    private string weeklyResetText = "";
    public string WeeklyResetText { get => weeklyResetText; private set => SetProperty(ref weeklyResetText, value); }

    private UsageAlertLevel weeklyAlertLevel;
    public UsageAlertLevel WeeklyAlertLevel { get => weeklyAlertLevel; private set => SetProperty(ref weeklyAlertLevel, value); }

    private bool hasWeeklyData;
    public bool HasWeeklyData { get => hasWeeklyData; private set => SetProperty(ref hasWeeklyData, value); }

    public void Update(AiProviderSnapshot s)
    {
        ProviderId = s.ProviderId;
        DisplayName = s.DisplayName;
        BadgeText = s.BadgeText;
        HasData = s.HasData;
        StatusHint = s.StatusHint;
        ActionLabel = s.ActionLabel;
        ActionKind = s.ActionKind;

        FiveHourLabel = s.FiveHour.Label;
        FiveHourUsedPercent = s.FiveHour.UsedPercent;
        FiveHourFillFraction = s.FiveHour.FillFraction;
        FiveHourValueText = s.FiveHour.ValueText;
        FiveHourResetText = s.FiveHour.ResetText;
        FiveHourAlertLevel = s.FiveHour.AlertLevel;
        HasFiveHourData = s.FiveHour.HasData;

        WeeklyLabel = s.Weekly.Label;
        WeeklyUsedPercent = s.Weekly.UsedPercent;
        WeeklyFillFraction = s.Weekly.FillFraction;
        WeeklyValueText = s.Weekly.ValueText;
        WeeklyResetText = s.Weekly.ResetText;
        WeeklyAlertLevel = s.Weekly.AlertLevel;
        HasWeeklyData = s.Weekly.HasData;
    }
}

/// <summary>
/// Standalone AI Limits widget aggregating real 5-hour and weekly subscription limits
/// from Antigravity CLI, Claude Code, and Codex with once-per-window 80% / 100% peeks.
/// </summary>
public sealed class AiLimitsWidgetViewModel : ObservableObject, IWidget, IPeekSource
{
    private readonly IReadOnlyList<IAiUsageProvider> providers;
    private readonly IClock clock;
    private readonly IAiLimitsCliProber? cliProber;
    private readonly Func<string, AiProviderActionKind, Task>? onProviderAction;
    private readonly HashSet<string> seenAlerts = new(StringComparer.Ordinal);
    private bool initialized;
    private readonly object refreshLock = new();
    private bool refreshRunning;
    private bool refreshRerun;
    private Task refreshTask = Task.CompletedTask;

    public AiLimitsWidgetViewModel(
        IReadOnlyList<IAiUsageProvider> providers,
        IClock clock,
        IAiLimitsCliProber? cliProber = null,
        Func<string, AiProviderActionKind, Task>? onProviderAction = null)
    {
        this.providers = providers;
        this.clock = clock;
        this.cliProber = cliProber;
        this.onProviderAction = onProviderAction;

        RefreshCommand = new AsyncRelayCommand(() => ProbeAndRefreshAsync(force: true));
        RunProviderActionCommand = new AsyncRelayCommand<AiProviderRowViewModel>(RunProviderActionAsync);
    }

    public string Id => WidgetIds.AiLimits;
    public string Title => "AI Limits";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;

    public event EventHandler? PeekRequested;

    public ObservableCollection<AiProviderRowViewModel> Providers { get; } = [];

    public bool IsPeekingEnabled { get; set; } = true;
    public bool IsBackgroundProbeEnabled { get; set; } = true;

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand<AiProviderRowViewModel> RunProviderActionCommand { get; }

    private AiLimitPeekInfo? latestPeek;
    public AiLimitPeekInfo? LatestPeek { get => latestPeek; private set => SetProperty(ref latestPeek, value); }

    private string lastUpdatedText = "";
    public string LastUpdatedText { get => lastUpdatedText; private set => SetProperty(ref lastUpdatedText, value); }

    /// <summary>Synchronously polls all providers and updates rows &amp; peeks (used in unit tests and fast pipe updates).</summary>
    public void Refresh()
    {
        var now = clock.Now;
        var snapshots = CollectSnapshots(now);
        ApplySnapshots(snapshots, now);
    }

    /// <summary>
    /// Polls providers off the UI thread so disk reads never hitch animations, then applies results on caller context.
    /// <para>
    /// Requests that arrive while a read is running are not dropped: they set <c>refreshRerun</c>,
    /// and the running loop reads once more before finishing ("coalescing": many requests
    /// during one read collapse into one extra read). Without this, a provider whose probe
    /// finished mid-read would never show its new numbers.
    /// </para>
    /// </summary>
    public Task RefreshAsync()
    {
        lock (refreshLock)
        {
            if (refreshRunning)
            {
                refreshRerun = true;
                return refreshTask;
            }

            refreshRunning = true;
            refreshTask = RunRefreshLoopAsync();
            return refreshTask;
        }
    }

    private async Task RunRefreshLoopAsync()
    {
        while (true)
        {
            var now = clock.Now;
            var snapshots = await Task.Run(() => CollectSnapshots(now));
            ApplySnapshots(snapshots, now);

            lock (refreshLock)
            {
                if (!refreshRerun)
                {
                    refreshRunning = false;
                    return;
                }
                refreshRerun = false;
            }
        }
    }

    private bool isRefreshing;
    private int probesRunning;

    /// <summary>True while a refresh is waiting on CLI probes (the refresh icon spins).</summary>
    public bool IsRefreshing { get => isRefreshing; private set => SetProperty(ref isRefreshing, value); }

    /// <summary>
    /// Refreshes local caches immediately, then silently probes connected CLIs (such as
    /// <c>agy.exe models</c>) off the UI thread. Each provider's numbers are re-read as soon
    /// as ITS probe finishes, so a fast provider doesn't wait for a slow one.
    /// </summary>
    public async Task ProbeAndRefreshAsync(bool force = false, CancellationToken ct = default)
    {
        await RefreshAsync();
        if (cliProber is null || (!force && !IsBackgroundProbeEnabled))
        {
            return;
        }

        // A counter (not a bool) so overlapping refreshes don't stop the spinner early.
        if (Interlocked.Increment(ref probesRunning) == 1)
        {
            IsRefreshing = true;
        }

        try
        {
            var probeTasks = providers.Select(async p =>
            {
                if (await cliProber.ProbeAsync(p.ProviderId, force, ct))
                {
                    await RefreshAsync();
                }
            });
            await Task.WhenAll(probeTasks);
        }
        finally
        {
            if (Interlocked.Decrement(ref probesRunning) == 0)
            {
                IsRefreshing = false;
            }
        }
    }

    private async Task RunProviderActionAsync(AiProviderRowViewModel? row)
    {
        if (row is null || row.ActionKind == AiProviderActionKind.None || onProviderAction is null)
        {
            return;
        }

        await onProviderAction(row.ProviderId, row.ActionKind);
        await RefreshAsync();
    }

    /// <summary>Silently probes a single provider (e.g. immediately after enabling its toggle in Settings).</summary>
    public async Task ProbeProviderAndRefreshAsync(string providerId, bool force = true, CancellationToken ct = default)
    {
        if (cliProber is null)
        {
            await RefreshAsync();
            return;
        }

        await cliProber.ProbeAsync(providerId, force, ct);
        await RefreshAsync();
    }

    private List<AiProviderSnapshot> CollectSnapshots(DateTimeOffset now)
    {
        var all = new List<AiProviderSnapshot>();
        foreach (var provider in providers)
        {
            try
            {
                all.AddRange(provider.ReadSnapshots(now));
            }
            catch (Exception)
            {
                // One misbehaving provider must never blank out the rest.
            }
        }
        return all;
    }

    private void ApplySnapshots(IReadOnlyList<AiProviderSnapshot> snapshots, DateTimeOffset now)
    {
        // Reconcile Providers collection in-place when order/ids match to keep scroll position stable.
        if (Providers.Count == snapshots.Count
            && Enumerable.Range(0, snapshots.Count).All(i => Providers[i].ProviderId == snapshots[i].ProviderId))
        {
            for (var i = 0; i < snapshots.Count; i++)
            {
                Providers[i].Update(snapshots[i]);
            }
        }
        else
        {
            Providers.Clear();
            foreach (var s in snapshots)
            {
                Providers.Add(new AiProviderRowViewModel(s));
            }
        }

        LastUpdatedText = $"Updated {ClockBatteryWidgetViewModel.FormatTime(now)}";

        AiLimitPeekInfo? pendingPeek = null;
        foreach (var s in snapshots)
        {
            if (!s.HasData)
            {
                continue;
            }
            CheckWindowAlert(s, s.FiveHour, ref pendingPeek);
            CheckWindowAlert(s, s.Weekly, ref pendingPeek);
        }

        if (!initialized)
        {
            initialized = true;
            return; // startup stays quiet: already-crossed thresholds were recorded in seenAlerts above
        }

        if (pendingPeek is not null && IsPeekingEnabled)
        {
            LatestPeek = pendingPeek;
            PeekRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CheckWindowAlert(AiProviderSnapshot provider, UsageWindow window, ref AiLimitPeekInfo? pendingPeek)
    {
        if (!window.HasData)
        {
            return;
        }

        var level = window.AlertLevel;
        if (level == UsageAlertLevel.Normal)
        {
            return;
        }

        var alertKey = $"{provider.ProviderId}:{window.Label}:{window.WindowKey}:{level}";
        if (!seenAlerts.Add(alertKey))
        {
            return;
        }

        // If a window jumped straight to Reached, also mark Warning seen so it never back-triggers.
        if (level == UsageAlertLevel.Reached)
        {
            seenAlerts.Add($"{provider.ProviderId}:{window.Label}:{window.WindowKey}:{UsageAlertLevel.Warning}");
        }

        var headline = level == UsageAlertLevel.Reached
            ? $"{provider.DisplayName} \u00B7 {window.Label} reached"
            : $"{provider.DisplayName} \u00B7 {window.Label} at {Math.Round(window.UsedPercent):0}% used";

        var detail = string.IsNullOrWhiteSpace(window.ResetText)
            ? window.ValueText
            : $"{window.ValueText} \u00B7 {window.ResetText}";

        // Prefer Reached over Warning if multiple windows trigger in the same tick.
        if (pendingPeek is null || level > pendingPeek.AlertLevel)
        {
            pendingPeek = new AiLimitPeekInfo(provider.DisplayName, headline, detail, level);
        }
    }
}
