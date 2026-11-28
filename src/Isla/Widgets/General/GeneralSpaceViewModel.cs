using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Settings;
using Isla.Widgets.Claude;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.Inbox;
using Isla.Widgets.NowPlaying;

namespace Isla.Widgets.General;

/// <summary>
/// ViewModel for General Space (page 1): wraps <see cref="ClockBatteryWidgetViewModel"/>
/// while merging open recent windows, Windows notifications, and Claude Code session alerts
/// into up to 6 deduplicated app tiles with inline peek.
/// </summary>
public sealed class GeneralSpaceViewModel : ObservableObject, IWidget
{
    private const int MaxTiles = 6;
    private const string ClaudeCanonicalKey = "claude";

    private sealed class IconBox(ImageSource? image)
    {
        public ImageSource? Image { get; } = image;
    }

    private sealed class TileDraft(string canonicalKey)
    {
        public string CanonicalKey { get; } = canonicalKey;
        public RecentAppInfo? RecentApp { get; set; }
        public ImageSource? FallbackRecentIcon { get; set; }
        public List<NotificationItem> Notifications { get; } = [];
        public List<ClaudeSessionViewModel> ClaudeAlertSessions { get; } = [];
        public bool HasWorkingClaudeSession { get; set; }
        public DateTimeOffset LatestWorkingClaudeAt { get; set; }
    }

    private readonly ClockBatteryWidgetViewModel clock;
    private readonly IRecentAppsTracker recentApps;
    private readonly INotificationSource notifications;
    private readonly ClaudeCodeWidgetViewModel claude;
    private readonly IWindowActivator activator;
    private readonly Func<byte[], ImageSource?> decodeIcon;
    private readonly ConditionalWeakTable<byte[], IconBox> iconCache = new();
    private readonly HashSet<uint> optimisticallyDismissedIds = [];
    private readonly HashSet<string> workingSessionIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> unreadFinishedSessionIds = new(StringComparer.Ordinal);
    private readonly HashSet<ClaudeSessionViewModel> observedClaudeSessions = [];

    public GeneralSpaceViewModel(
        ClockBatteryWidgetViewModel clock,
        IRecentAppsTracker recentApps,
        INotificationSource notifications,
        ClaudeCodeWidgetViewModel claude,
        IWindowActivator activator,
        Func<byte[], ImageSource?> decodeIcon)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.recentApps = recentApps ?? throw new ArgumentNullException(nameof(recentApps));
        this.notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        this.claude = claude ?? throw new ArgumentNullException(nameof(claude));
        this.activator = activator ?? throw new ArgumentNullException(nameof(activator));
        this.decodeIcon = decodeIcon ?? throw new ArgumentNullException(nameof(decodeIcon));

        ClickTileCommand = new RelayCommand<GeneralSpaceTileViewModel>(ClickTile);
        BackCommand = new RelayCommand(() => PeekingTile = null);
        OpenPeekingAppCommand = new RelayCommand(OpenPeekingApp);
        OpenPeekItemCommand = new RelayCommand<GeneralPeekItemViewModel>(OpenPeekItem);
        DismissPeekItemCommand = new RelayCommand<GeneralPeekItemViewModel>(DismissPeekItem);
        ClearPeekingTileCommand = new RelayCommand(ClearPeekingTile);

        this.clock.PropertyChanged += OnClockPropertyChanged;
        this.recentApps.Changed += (_, _) => RebuildTiles();
        this.notifications.Changed += (_, _) => RebuildTiles();
        this.notifications.Added += OnNotificationAdded;
        this.claude.Sessions.CollectionChanged += OnClaudeSessionsCollectionChanged;

        foreach (var session in this.claude.Sessions)
        {
            ObserveClaudeSession(session);
            if (session.Status == ClaudeSessionStatus.Working)
            {
                workingSessionIds.Add(session.SessionId);
            }
        }

        RebuildTiles();
    }

    public string Id => WidgetIds.Clock;
    public string Title => "General";
    public int Priority => WidgetPriority.Clock;
    public bool IsActive => true;

    public ClockBatteryWidgetViewModel Clock => clock;
    public string CollapsedText => clock.CollapsedText;

    public ObservableCollection<GeneralSpaceTileViewModel> Tiles { get; } = [];

    private GeneralSpaceTileViewModel? peekingTile;
    public GeneralSpaceTileViewModel? PeekingTile
    {
        get => peekingTile;
        private set
        {
            if (SetProperty(ref peekingTile, value))
            {
                OnPropertyChanged(nameof(IsPeeking));
                OnPropertyChanged(nameof(ShowEmptyState));
            }
        }
    }

    public bool IsPeeking => PeekingTile is not null;
    public bool HasTiles => Tiles.Count > 0;
    public bool ShowEmptyState => !IsPeeking && !HasTiles;

    public event EventHandler? WindowActivated;

    public IRelayCommand<GeneralSpaceTileViewModel> ClickTileCommand { get; }
    public IRelayCommand BackCommand { get; }
    public IRelayCommand OpenPeekingAppCommand { get; }
    public IRelayCommand<GeneralPeekItemViewModel> OpenPeekItemCommand { get; }
    public IRelayCommand<GeneralPeekItemViewModel> DismissPeekItemCommand { get; }
    public IRelayCommand ClearPeekingTileCommand { get; }

    public void OnIslandExpandedChanged(bool isGeneralExpanded)
    {
        if (isGeneralExpanded)
        {
            recentApps.PruneClosedWindows();
            RebuildTiles();
        }
        else
        {
            PeekingTile = null;
        }
    }

    private void ClickTile(GeneralSpaceTileViewModel? tile)
    {
        if (tile is null)
        {
            return;
        }

        if (tile.HasBadge)
        {
            PeekingTile = tile;
            return;
        }

        var targetHwnd = tile.Hwnd != IntPtr.Zero
            ? tile.Hwnd
            : tile.IsClaudeTile
                ? recentApps.FindBestClaudeHostWindow(null)
                : null;

        ActivateTarget(targetHwnd, tile.AppUserModelId);
    }

    private void OpenPeekingApp()
    {
        var tile = PeekingTile;
        if (tile is null)
        {
            return;
        }

        var targetHwnd = ResolveTileHwndForOpen(tile, preferredClaudeSession: null);
        ActivateTarget(targetHwnd, tile.AppUserModelId);
        ClearTileAlertsAndExitPeek(tile);
    }

    private void OpenPeekItem(GeneralPeekItemViewModel? item)
    {
        var tile = PeekingTile;
        if (item is null || tile is null)
        {
            return;
        }

        var targetHwnd = ResolveTileHwndForOpen(tile, item.ClaudeSession);
        ActivateTarget(targetHwnd, tile.AppUserModelId);

        uint? notificationToDismiss = null;
        if (item.NotificationId is { } notifId)
        {
            notificationToDismiss = notifId;
            optimisticallyDismissedIds.Add(notifId);
        }

        if (item.ClaudeSession is { Status: ClaudeSessionStatus.Done } session)
        {
            unreadFinishedSessionIds.Remove(session.SessionId);
        }

        PeekingTile = null;

        if (notificationToDismiss is { } id)
        {
            notifications.Dismiss(id);
        }

        RebuildTiles();
    }

    private void DismissPeekItem(GeneralPeekItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.NotificationId is { } notifId)
        {
            optimisticallyDismissedIds.Add(notifId);
            notifications.Dismiss(notifId);
        }

        if (item.ClaudeSession is { } session)
        {
            workingSessionIds.Remove(session.SessionId);
            unreadFinishedSessionIds.Remove(session.SessionId);
            claude.DismissCommand.Execute(session);
        }

        RebuildTiles();
    }

    private void ClearPeekingTile()
    {
        var tile = PeekingTile;
        if (tile is null)
        {
            return;
        }

        ClearTileAlertsAndExitPeek(tile);
    }

    private void ClearTileAlertsAndExitPeek(GeneralSpaceTileViewModel tile)
    {
        var notificationIds = new List<uint>();
        foreach (var item in tile.PeekItems)
        {
            if (item.NotificationId is { } id)
            {
                notificationIds.Add(id);
                optimisticallyDismissedIds.Add(id);
            }

            if (item.ClaudeSession is { Status: ClaudeSessionStatus.Done } session)
            {
                unreadFinishedSessionIds.Remove(session.SessionId);
            }
        }

        PeekingTile = null;

        foreach (var id in notificationIds)
        {
            notifications.Dismiss(id);
        }

        RebuildTiles();
    }

    private IntPtr? ResolveTileHwndForOpen(GeneralSpaceTileViewModel tile, ClaudeSessionViewModel? preferredClaudeSession)
    {
        if (preferredClaudeSession is not null)
        {
            return recentApps.FindBestClaudeHostWindow(preferredClaudeSession.ProjectName)
                ?? (tile.Hwnd != IntPtr.Zero ? tile.Hwnd : null);
        }

        if (tile.Hwnd != IntPtr.Zero)
        {
            return tile.Hwnd;
        }

        if (tile.IsClaudeTile)
        {
            var projectName = tile.PeekItems
                .FirstOrDefault(static p => p.ClaudeSession is not null)
                ?.ClaudeSession
                ?.ProjectName;
            return recentApps.FindBestClaudeHostWindow(projectName);
        }

        return null;
    }

    private void ActivateTarget(IntPtr? hwnd, string? appUserModelId)
    {
        if (hwnd is { } validHwnd && validHwnd != IntPtr.Zero)
        {
            // Raise before Win32 activation so IslandWindow suppresses restoring the prior foreground window.
            WindowActivated?.Invoke(this, EventArgs.Empty);
            activator.Activate(validHwnd);
            return;
        }

        if (!string.IsNullOrWhiteSpace(appUserModelId))
        {
            WindowActivated?.Invoke(this, EventArgs.Empty);
            notifications.OpenApp(appUserModelId);
        }
    }

    private void RebuildTiles()
    {
        var currentNotifications = notifications.Current;
        var presentIds = new HashSet<uint>(currentNotifications.Count);
        foreach (var item in currentNotifications)
        {
            presentIds.Add(item.Id);
        }

        // Release optimistic IDs once the underlying notification source snapshot drops them.
        optimisticallyDismissedIds.RemoveWhere(id => !presentIds.Contains(id));

        var drafts = new Dictionary<string, TileDraft>(StringComparer.Ordinal);

        foreach (var item in currentNotifications)
        {
            if (optimisticallyDismissedIds.Contains(item.Id))
            {
                continue;
            }

            var key = AppTileMatcher.CanonicalKey(item.AppName, item.AppUserModelId);
            GetOrCreateDraft(drafts, key).Notifications.Add(item);
        }

        foreach (var app in recentApps.Current)
        {
            var key = AppTileMatcher.CanonicalKey(app.DisplayName, null, app.ProcessName);
            var draft = GetOrCreateDraft(drafts, key);
            draft.FallbackRecentIcon ??= app.Icon;
            if (draft.RecentApp is null || app.LastFocusedAt > draft.RecentApp.LastFocusedAt)
            {
                draft.RecentApp = app;
            }
        }

        MergeClaudeSessions(drafts);

        var built = new List<GeneralSpaceTileViewModel>(drafts.Count);
        foreach (var draft in drafts.Values)
        {
            built.Add(BuildTile(draft));
        }

        built.Sort(CompareTiles);
        if (built.Count > MaxTiles)
        {
            built.RemoveRange(MaxTiles, built.Count - MaxTiles);
        }

        var hadTiles = HasTiles;
        Tiles.Clear();
        foreach (var tile in built)
        {
            Tiles.Add(tile);
        }

        if (hadTiles != HasTiles)
        {
            OnPropertyChanged(nameof(HasTiles));
            OnPropertyChanged(nameof(ShowEmptyState));
        }

        if (PeekingTile is not null)
        {
            var refreshed = built.FirstOrDefault(
                t => string.Equals(t.CanonicalKey, PeekingTile.CanonicalKey, StringComparison.Ordinal));
            PeekingTile = refreshed is { HasBadge: true } ? refreshed : null;
        }
    }

    private void MergeClaudeSessions(Dictionary<string, TileDraft> drafts)
    {
        var hasWorking = false;
        var latestWorkingAt = DateTimeOffset.MinValue;
        List<ClaudeSessionViewModel>? alerts = null;

        foreach (var session in claude.Sessions)
        {
            if (session.Status == ClaudeSessionStatus.Working)
            {
                hasWorking = true;
                if (session.UpdatedAt > latestWorkingAt)
                {
                    latestWorkingAt = session.UpdatedAt;
                }
            }
            else if (session.Status == ClaudeSessionStatus.NeedsYou
                     || (session.Status == ClaudeSessionStatus.Done
                         && unreadFinishedSessionIds.Contains(session.SessionId)))
            {
                alerts ??= [];
                alerts.Add(session);
            }
        }

        if (!drafts.TryGetValue(ClaudeCanonicalKey, out var claudeDraft))
        {
            if (!hasWorking && alerts is null)
            {
                return;
            }

            claudeDraft = GetOrCreateDraft(drafts, ClaudeCanonicalKey);
        }

        claudeDraft.HasWorkingClaudeSession = hasWorking;
        claudeDraft.LatestWorkingClaudeAt = latestWorkingAt;
        if (alerts is not null)
        {
            claudeDraft.ClaudeAlertSessions.AddRange(alerts);
        }
    }

    private GeneralSpaceTileViewModel BuildTile(TileDraft draft)
    {
        draft.Notifications.Sort((a, b) => b.CreatedAt.CompareTo(a.CreatedAt));

        var peekItems = new List<GeneralPeekItemViewModel>(
            draft.ClaudeAlertSessions.Count + draft.Notifications.Count);
        foreach (var session in draft.ClaudeAlertSessions)
        {
            peekItems.Add(GeneralPeekItemViewModel.FromClaudeSession(session));
        }

        string? aumid = null;
        ImageSource? notificationIcon = null;
        string? notificationAppName = null;
        foreach (var notification in draft.Notifications)
        {
            peekItems.Add(GeneralPeekItemViewModel.FromNotification(notification));
            if (aumid is null && !string.IsNullOrWhiteSpace(notification.AppUserModelId))
            {
                aumid = notification.AppUserModelId.Trim();
            }

            if (notificationAppName is null && !string.IsNullOrWhiteSpace(notification.AppName))
            {
                notificationAppName = notification.AppName.Trim();
            }

            notificationIcon ??= DecodeIcon(notification.AppIconBytes);
        }

        peekItems.Sort(ComparePeekItems);

        var isClaudeTile = string.Equals(draft.CanonicalKey, ClaudeCanonicalKey, StringComparison.Ordinal);
        var displayName = ResolveTileDisplayName(draft, isClaudeTile, notificationAppName, aumid);
        var icon = draft.RecentApp?.Icon ?? draft.FallbackRecentIcon ?? notificationIcon;
        var hwnd = draft.RecentApp?.Hwnd ?? IntPtr.Zero;

        DateTimeOffset sortTimestamp;
        if (peekItems.Count > 0)
        {
            sortTimestamp = peekItems[0].Timestamp;
            for (var i = 1; i < peekItems.Count; i++)
            {
                if (peekItems[i].Timestamp > sortTimestamp)
                {
                    sortTimestamp = peekItems[i].Timestamp;
                }
            }
        }
        else if (draft.RecentApp is not null && draft.HasWorkingClaudeSession)
        {
            sortTimestamp = draft.RecentApp.LastFocusedAt >= draft.LatestWorkingClaudeAt
                ? draft.RecentApp.LastFocusedAt
                : draft.LatestWorkingClaudeAt;
        }
        else if (draft.RecentApp is not null)
        {
            sortTimestamp = draft.RecentApp.LastFocusedAt;
        }
        else
        {
            sortTimestamp = draft.LatestWorkingClaudeAt;
        }

        var tooltipText = !string.IsNullOrWhiteSpace(draft.RecentApp?.WindowTitle)
            ? draft.RecentApp!.WindowTitle.Trim()
            : displayName;

        return new GeneralSpaceTileViewModel(
            canonicalKey: draft.CanonicalKey,
            displayName: displayName,
            icon: icon,
            isWorking: isClaudeTile && draft.HasWorkingClaudeSession,
            hwnd: hwnd,
            appUserModelId: aumid,
            isClaudeTile: isClaudeTile,
            sortTimestamp: sortTimestamp,
            peekItems: peekItems,
            tooltipText: tooltipText);
    }

    private static string ResolveTileDisplayName(
        TileDraft draft,
        bool isClaudeTile,
        string? notificationAppName,
        string? aumid)
    {
        if (!string.IsNullOrWhiteSpace(draft.RecentApp?.DisplayName))
        {
            return draft.RecentApp!.DisplayName.Trim();
        }

        if (isClaudeTile)
        {
            return "Claude";
        }

        if (!string.IsNullOrWhiteSpace(notificationAppName))
        {
            return notificationAppName;
        }

        if (!string.IsNullOrWhiteSpace(aumid))
        {
            var fromAumid = AppNames.FromAppId(aumid).Trim();
            if (fromAumid.Length > 0)
            {
                return fromAumid;
            }
        }

        return draft.CanonicalKey;
    }

    private static TileDraft GetOrCreateDraft(Dictionary<string, TileDraft> drafts, string key)
    {
        if (!drafts.TryGetValue(key, out var draft))
        {
            draft = new TileDraft(key);
            drafts[key] = draft;
        }

        return draft;
    }

    private static int CompareTiles(GeneralSpaceTileViewModel a, GeneralSpaceTileViewModel b)
    {
        var badgeCmp = b.HasBadge.CompareTo(a.HasBadge);
        if (badgeCmp != 0)
        {
            return badgeCmp;
        }

        var timeCmp = b.SortTimestamp.CompareTo(a.SortTimestamp);
        if (timeCmp != 0)
        {
            return timeCmp;
        }

        return string.Compare(a.CanonicalKey, b.CanonicalKey, StringComparison.Ordinal);
    }

    private static int ComparePeekItems(GeneralPeekItemViewModel a, GeneralPeekItemViewModel b)
    {
        var urgentCmp = b.IsUrgent.CompareTo(a.IsUrgent);
        if (urgentCmp != 0)
        {
            return urgentCmp;
        }

        var timeCmp = b.Timestamp.CompareTo(a.Timestamp);
        if (timeCmp != 0)
        {
            return timeCmp;
        }

        return string.Compare(a.Key, b.Key, StringComparison.Ordinal);
    }

    private ImageSource? DecodeIcon(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 })
        {
            return null;
        }

        if (iconCache.TryGetValue(bytes, out var cached))
        {
            return cached.Image;
        }

        var decoded = decodeIcon(bytes);
        iconCache.AddOrUpdate(bytes, new IconBox(decoded));
        return decoded;
    }

    private void OnClockPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(ClockBatteryWidgetViewModel.CollapsedText))
        {
            OnPropertyChanged(nameof(CollapsedText));
        }
    }

    private void OnNotificationAdded(object? sender, NotificationItem item)
    {
        if (optimisticallyDismissedIds.Remove(item.Id))
        {
            RebuildTiles();
        }
    }

    private void OnClaudeSessionsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            SyncAllObservedClaudeSessions();
            RebuildTiles();
            return;
        }

        if (e.Action != NotifyCollectionChangedAction.Move)
        {
            if (e.OldItems is not null)
            {
                foreach (ClaudeSessionViewModel removed in e.OldItems)
                {
                    UnobserveClaudeSession(removed);
                    workingSessionIds.Remove(removed.SessionId);
                    unreadFinishedSessionIds.Remove(removed.SessionId);
                }
            }

            if (e.NewItems is not null)
            {
                foreach (ClaudeSessionViewModel added in e.NewItems)
                {
                    ObserveClaudeSession(added);
                    TrackClaudeStatusTransition(added);
                }
            }
        }

        RebuildTiles();
    }

    private void OnClaudeSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ClaudeSessionViewModel session)
        {
            return;
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(ClaudeSessionViewModel.Status))
        {
            TrackClaudeStatusTransition(session);
            RebuildTiles();
            return;
        }

        if (e.PropertyName is nameof(ClaudeSessionViewModel.Detail)
            or nameof(ClaudeSessionViewModel.ProjectName)
            or nameof(ClaudeSessionViewModel.UpdatedAt))
        {
            RebuildTiles();
        }
    }

    private void ObserveClaudeSession(ClaudeSessionViewModel session)
    {
        if (observedClaudeSessions.Add(session))
        {
            session.PropertyChanged += OnClaudeSessionPropertyChanged;
        }
    }

    private void UnobserveClaudeSession(ClaudeSessionViewModel session)
    {
        if (observedClaudeSessions.Remove(session))
        {
            session.PropertyChanged -= OnClaudeSessionPropertyChanged;
        }
    }

    private void SyncAllObservedClaudeSessions()
    {
        var currentSessions = new HashSet<ClaudeSessionViewModel>(claude.Sessions);
        foreach (var stale in observedClaudeSessions.Where(s => !currentSessions.Contains(s)).ToList())
        {
            UnobserveClaudeSession(stale);
        }

        var currentIds = new HashSet<string>(claude.Sessions.Select(s => s.SessionId), StringComparer.Ordinal);
        workingSessionIds.RemoveWhere(id => !currentIds.Contains(id));
        unreadFinishedSessionIds.RemoveWhere(id => !currentIds.Contains(id));

        foreach (var session in claude.Sessions)
        {
            if (observedClaudeSessions.Add(session))
            {
                session.PropertyChanged += OnClaudeSessionPropertyChanged;
                TrackClaudeStatusTransition(session);
            }
        }
    }

    private void TrackClaudeStatusTransition(ClaudeSessionViewModel session)
    {
        if (session.Status == ClaudeSessionStatus.Working)
        {
            workingSessionIds.Add(session.SessionId);
            unreadFinishedSessionIds.Remove(session.SessionId);
        }
        else if (session.Status == ClaudeSessionStatus.Done && workingSessionIds.Remove(session.SessionId))
        {
            unreadFinishedSessionIds.Add(session.SessionId);
        }
    }
}
