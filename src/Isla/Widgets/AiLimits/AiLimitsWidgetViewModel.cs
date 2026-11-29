using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Settings;
using Isla.Widgets.ClockBattery;

namespace Isla.Widgets.AiLimits;

/// <summary>Compact alert info displayed in the 340x64 peek card when an AI hits 80% or 100%.</summary>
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
    public string DisplayName { get; private set; } = "";
    public string SourceLabel { get; private set; } = "";
    public bool SupportsManualIncrement { get; private set; }

    private string primaryLabel = "";
    public string PrimaryLabel { get => primaryLabel; private set => SetProperty(ref primaryLabel, value); }

    private double primaryPercent;
    public double PrimaryPercent { get => primaryPercent; private set => SetProperty(ref primaryPercent, value); }

    private double primaryFillFraction;
    public double PrimaryFillFraction { get => primaryFillFraction; private set => SetProperty(ref primaryFillFraction, value); }

    private string primarySummary = "";
    public string PrimarySummary { get => primarySummary; private set => SetProperty(ref primarySummary, value); }

    private string primaryReset = "";
    public string PrimaryReset { get => primaryReset; private set => SetProperty(ref primaryReset, value); }

    private UsageAlertLevel primaryAlertLevel;
    public UsageAlertLevel PrimaryAlertLevel { get => primaryAlertLevel; private set => SetProperty(ref primaryAlertLevel, value); }

    private string secondaryLabel = "";
    public string SecondaryLabel { get => secondaryLabel; private set => SetProperty(ref secondaryLabel, value); }

    private double secondaryPercent;
    public double SecondaryPercent { get => secondaryPercent; private set => SetProperty(ref secondaryPercent, value); }

    private double secondaryFillFraction;
    public double SecondaryFillFraction { get => secondaryFillFraction; private set => SetProperty(ref secondaryFillFraction, value); }

    private string secondarySummary = "";
    public string SecondarySummary { get => secondarySummary; private set => SetProperty(ref secondarySummary, value); }

    private string secondaryReset = "";
    public string SecondaryReset { get => secondaryReset; private set => SetProperty(ref secondaryReset, value); }

    private UsageAlertLevel secondaryAlertLevel;
    public UsageAlertLevel SecondaryAlertLevel { get => secondaryAlertLevel; private set => SetProperty(ref secondaryAlertLevel, value); }

    public void Update(AiProviderSnapshot s)
    {
        ProviderId = s.ProviderId;
        DisplayName = s.DisplayName;
        SourceLabel = s.SourceLabel;
        SupportsManualIncrement = s.SupportsManualIncrement;

        PrimaryLabel = s.Primary.Label;
        PrimaryPercent = s.Primary.Percent;
        PrimaryFillFraction = s.Primary.FillFraction;
        PrimarySummary = s.Primary.SummaryText;
        PrimaryReset = s.Primary.ResetText;
        PrimaryAlertLevel = s.Primary.AlertLevel;

        SecondaryLabel = s.Secondary.Label;
        SecondaryPercent = s.Secondary.Percent;
        SecondaryFillFraction = s.Secondary.FillFraction;
        SecondarySummary = s.Secondary.SummaryText;
        SecondaryReset = s.Secondary.ResetText;
        SecondaryAlertLevel = s.Secondary.AlertLevel;
    }
}

/// <summary>
/// Standalone AI Limits widget aggregating pluggable local AI usage providers
/// (Claude Code, Codex, Antigravity &amp; custom agents) with once-per-window 80% / 100% peeks.
/// </summary>
public sealed class AiLimitsWidgetViewModel : ObservableObject, IWidget, IPeekSource
{
    private readonly IReadOnlyList<IAiUsageProvider> providers;
    private readonly IClock clock;
    private readonly Action<string>? onManualIncrement;
    private readonly HashSet<string> seenAlerts = new(StringComparer.Ordinal);
    private bool initialized;
    private int refreshInFlight;

    public AiLimitsWidgetViewModel(
        IReadOnlyList<IAiUsageProvider> providers,
        IClock clock,
        Action<string>? onManualIncrement = null)
    {
        this.providers = providers;
        this.clock = clock;
        this.onManualIncrement = onManualIncrement;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        IncrementAgentCommand = new RelayCommand<string>(IncrementAgent);
    }

    public string Id => WidgetIds.AiLimits;
    public string Title => "AI Limits";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;

    public event EventHandler? PeekRequested;

    public ObservableCollection<AiProviderRowViewModel> Providers { get; } = [];

    public bool IsPeekingEnabled { get; set; } = true;

    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand<string> IncrementAgentCommand { get; }

    private AiLimitPeekInfo? latestPeek;
    public AiLimitPeekInfo? LatestPeek { get => latestPeek; private set => SetProperty(ref latestPeek, value); }

    private string lastUpdatedText = "";
    public string LastUpdatedText { get => lastUpdatedText; private set => SetProperty(ref lastUpdatedText, value); }

    /// <summary>Synchronously polls all providers and updates rows &amp; peeks (used in unit tests and fast hook updates).</summary>
    public void Refresh()
    {
        var now = clock.Now;
        var snapshots = CollectSnapshots(now);
        ApplySnapshots(snapshots, now);
    }

    /// <summary>Polls providers off the UI thread so disk reads never hitch animations, then applies results on caller context.</summary>
    public async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref refreshInFlight, 1) == 1)
        {
            return;
        }

        try
        {
            var now = clock.Now;
            var snapshots = await Task.Run(() => CollectSnapshots(now));
            ApplySnapshots(snapshots, now);
        }
        finally
        {
            Volatile.Write(ref refreshInFlight, 0);
        }
    }

    private void IncrementAgent(string? providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId) || onManualIncrement is null)
        {
            return;
        }

        onManualIncrement(providerId);
        Refresh();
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

        LastUpdatedText = $"Updated {now:HH:mm}";

        AiLimitPeekInfo? pendingPeek = null;
        foreach (var s in snapshots)
        {
            CheckWindowAlert(s, s.Primary, ref pendingPeek);
            CheckWindowAlert(s, s.Secondary, ref pendingPeek);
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
            ? $"{provider.DisplayName} · {window.Label} limit reached"
            : $"{provider.DisplayName} · {window.Label} at {Math.Round(window.Percent):0}%";

        var detail = string.IsNullOrWhiteSpace(window.ResetText)
            ? window.SummaryText
            : $"{window.SummaryText} · {window.ResetText}";

        // Prefer Reached over Warning if multiple windows trigger in the same tick.
        if (pendingPeek is null || level > pendingPeek.AlertLevel)
        {
            pendingPeek = new AiLimitPeekInfo(provider.DisplayName, headline, detail, level);
        }
    }
}
