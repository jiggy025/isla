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
using Isla.Widgets.Launcher;

namespace Isla.Widgets.General;

/// <summary>
/// ViewModel for General Space (page 1): wraps <see cref="ClockBatteryWidgetViewModel"/>
/// while showing only the user's cherry-picked watched apps (up to 6) plus a "+" tile
/// to add notification-capable apps or AI agents inline.
/// </summary>
public sealed class GeneralSpaceViewModel : ObservableObject, IWidget
{
    private const int MaxTiles = AppSettings.MaxGeneralApps;
    private const string ClaudeCanonicalKey = "claude";

    private sealed class IconBox(ImageSource? image)
    {
        public ImageSource? Image { get; } = image;
    }

    private sealed class TileDraft(WatchedAppSetting setting, int pickedOrder, bool isTemporary = false)
    {
        public WatchedAppSetting Setting { get; } = setting;
        public string CanonicalKey => Setting.Key;
        public int PickedOrder { get; } = pickedOrder;
        public bool IsTemporary { get; } = isTemporary;
        public RecentAppInfo? RecentApp { get; set; }
        public ImageSource? FallbackRecentIcon { get; set; }
        public List<NotificationItem> Notifications { get; } = [];
        public List<ClaudeSessionViewModel> ListedAiSessions { get; } = [];
        public bool HasWorkingAiSession { get; set; }
        public DateTimeOffset LatestWorkingAiAt { get; set; }
    }

    private readonly ClockBatteryWidgetViewModel clock;
    private readonly IRecentAppsTracker recentApps;
    private readonly INotificationSource notifications;
    private readonly ClaudeCodeWidgetViewModel claude;
    private readonly IWindowActivator activator;
    private readonly Func<byte[], ImageSource?> decodeIcon;
    private readonly INotificationAppCatalog catalog;
    private readonly IAiHookController hookController;
    private readonly IProcessLauncher launcher;
    private readonly Func<string, ImageSource?> fileIconFor;
    private readonly Func<string, ImageSource?> aumidIconFor;
    private readonly List<WatchedAppSetting> watchedApps = [];
    private readonly Dictionary<string, ImageSource?> candidateIconsByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImageSource?> exeIconsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource?> aumidIconsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConditionalWeakTable<byte[], IconBox> iconCache = new();
    private readonly HashSet<uint> optimisticallyDismissedIds = [];
    private readonly Dictionary<string, long> seenCompletedCounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> unreadFinishedSessionKeys = new(StringComparer.Ordinal);
    private readonly HashSet<ClaudeSessionViewModel> observedClaudeSessions = [];

    // Agents the user just removed from General: no temporary tile for them until their
    // current sessions end, or "Remove" would look like it did nothing.
    private readonly HashSet<string> removedAgentKeys = new(StringComparer.Ordinal);

    public GeneralSpaceViewModel(
        ClockBatteryWidgetViewModel clock,
        IRecentAppsTracker recentApps,
        INotificationSource notifications,
        ClaudeCodeWidgetViewModel claude,
        IWindowActivator activator,
        Func<byte[], ImageSource?> decodeIcon,
        IReadOnlyList<WatchedAppSetting> initialWatchedApps,
        INotificationAppCatalog catalog,
        IAiHookController hookController,
        IProcessLauncher launcher,
        Func<string, ImageSource?>? fileIconFor = null,
        Func<string, ImageSource?>? aumidIconFor = null)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.recentApps = recentApps ?? throw new ArgumentNullException(nameof(recentApps));
        this.notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        this.claude = claude ?? throw new ArgumentNullException(nameof(claude));
        this.activator = activator ?? throw new ArgumentNullException(nameof(activator));
        this.decodeIcon = decodeIcon ?? throw new ArgumentNullException(nameof(decodeIcon));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.hookController = hookController ?? throw new ArgumentNullException(nameof(hookController));
        this.launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        this.fileIconFor = fileIconFor ?? (_ => null);
        this.aumidIconFor = aumidIconFor ?? (_ => null);

        LoadInitialWatchedApps(initialWatchedApps ?? throw new ArgumentNullException(nameof(initialWatchedApps)));

        ClickTileCommand = new RelayCommand<GeneralSpaceTileViewModel>(ClickTile);
        BackCommand = new RelayCommand(ExitOverlay);
        OpenPeekingAppCommand = new RelayCommand(OpenPeekingApp);
        OpenPeekItemCommand = new RelayCommand<GeneralPeekItemViewModel>(OpenPeekItem);
        DismissPeekItemCommand = new RelayCommand<GeneralPeekItemViewModel>(DismissPeekItem);
        ClearPeekingTileCommand = new RelayCommand(ClearPeekingTile);
        OpenPickerCommand = new RelayCommand(OpenPicker);
        ClosePickerCommand = new RelayCommand(() => IsPickingApp = false);
        AddWatchedAppCommand = new RelayCommand<NotificationAppCandidate>(AddWatchedApp);
        RemoveWatchedAppCommand = new RelayCommand<GeneralSpaceTileViewModel>(RemoveWatchedApp);
        ToggleHooksCommand = new RelayCommand<GeneralSpaceTileViewModel>(ToggleHooks);

        this.clock.PropertyChanged += OnClockPropertyChanged;
        this.recentApps.Changed += (_, _) => RebuildTiles();
        this.notifications.Changed += (_, _) => RebuildTiles();
        this.notifications.Added += OnNotificationAdded;
        this.claude.Sessions.CollectionChanged += OnClaudeSessionsCollectionChanged;

        foreach (var session in this.claude.Sessions)
        {
            ObserveClaudeSession(session);
            seenCompletedCounts[SessionKey(session)] = session.CompletedCount;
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
    public ObservableCollection<NotificationAppCandidate> AvailableApps { get; } = [];

    /// <summary>The current cherry-picked watched apps, in order, ready to be persisted.</summary>
    public IReadOnlyList<WatchedAppSetting> WatchedApps => watchedApps;

    private GeneralSpaceTileViewModel? peekingTile;
    public GeneralSpaceTileViewModel? PeekingTile
    {
        get => peekingTile;
        private set
        {
            if (SetProperty(ref peekingTile, value))
            {
                if (value is not null && isPickingApp)
                {
                    isPickingApp = false;
                    OnPropertyChanged(nameof(IsPickingApp));
                }

                OnPropertyChanged(nameof(IsPeeking));
                OnPropertyChanged(nameof(IsGridVisible));
            }
        }
    }

    private bool isPickingApp;
    public bool IsPickingApp
    {
        get => isPickingApp;
        private set
        {
            if (SetProperty(ref isPickingApp, value))
            {
                if (value && peekingTile is not null)
                {
                    peekingTile = null;
                    OnPropertyChanged(nameof(PeekingTile));
                    OnPropertyChanged(nameof(IsPeeking));
                }

                OnPropertyChanged(nameof(IsGridVisible));
            }
        }
    }

    private string? lastHookError;
    public string? LastHookError
    {
        get => lastHookError;
        private set => SetProperty(ref lastHookError, value);
    }

    public bool IsPeeking => PeekingTile is not null;
    public bool IsGridVisible => !IsPeeking && !IsPickingApp;
    public bool HasAvailableApps => AvailableApps.Count > 0;
    public bool HasNoWatchedApps => watchedApps.Count == 0;

    public event EventHandler? WindowActivated;
    public event EventHandler? WatchedAppsChanged;

    public IRelayCommand<GeneralSpaceTileViewModel> ClickTileCommand { get; }
    public IRelayCommand BackCommand { get; }
    public IRelayCommand OpenPeekingAppCommand { get; }
    public IRelayCommand<GeneralPeekItemViewModel> OpenPeekItemCommand { get; }
    public IRelayCommand<GeneralPeekItemViewModel> DismissPeekItemCommand { get; }
    public IRelayCommand ClearPeekingTileCommand { get; }
    public IRelayCommand OpenPickerCommand { get; }
    public IRelayCommand ClosePickerCommand { get; }
    public IRelayCommand<NotificationAppCandidate> AddWatchedAppCommand { get; }
    public IRelayCommand<GeneralSpaceTileViewModel> RemoveWatchedAppCommand { get; }
    public IRelayCommand<GeneralSpaceTileViewModel> ToggleHooksCommand { get; }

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
            IsPickingApp = false;
            LastHookError = null;
        }
    }

    public void AddCustomExecutable(string? exePath, string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return;
        }

        var trimmedPath = exePath.Trim();
        var processName = Path.GetFileNameWithoutExtension(trimmedPath);
        if (string.IsNullOrWhiteSpace(processName))
        {
            return;
        }

        var friendly = !string.IsNullOrWhiteSpace(displayName)
            ? displayName.Trim()
            : AppTileMatcher.FriendlyName(null, null, processName);
        var key = AppTileMatcher.CanonicalKey(friendly, null, processName);

        IsPickingApp = false;

        if (watchedApps.Count >= MaxTiles
            || watchedApps.Any(w => string.Equals(w.Key, key, StringComparison.Ordinal)))
        {
            return;
        }

        watchedApps.Add(new WatchedAppSetting
        {
            Key = key,
            DisplayName = friendly,
            ExecutablePath = trimmedPath,
        });

        OnPropertyChanged(nameof(HasNoWatchedApps));
        RebuildTiles();
        WatchedAppsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadInitialWatchedApps(IReadOnlyList<WatchedAppSetting> initial)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in initial)
        {
            if (item is null || watchedApps.Count >= MaxTiles)
            {
                continue;
            }

            var processName = string.IsNullOrWhiteSpace(item.ExecutablePath)
                ? null
                : Path.GetFileNameWithoutExtension(item.ExecutablePath);
            var key = AppTileMatcher.CanonicalKey(
                !string.IsNullOrWhiteSpace(item.Key) ? item.Key : item.DisplayName,
                item.AppUserModelId,
                processName);

            if (key.Length == 0 || !seen.Add(key))
            {
                continue;
            }

            var displayName = !string.IsNullOrWhiteSpace(item.DisplayName)
                ? item.DisplayName.Trim()
                : AppTileMatcher.FriendlyName(null, null, key);

            watchedApps.Add(new WatchedAppSetting
            {
                Key = key,
                DisplayName = displayName,
                AppUserModelId = string.IsNullOrWhiteSpace(item.AppUserModelId) ? null : item.AppUserModelId.Trim(),
                ExecutablePath = string.IsNullOrWhiteSpace(item.ExecutablePath) ? null : item.ExecutablePath.Trim(),
                IconPath = string.IsNullOrWhiteSpace(item.IconPath) ? null : item.IconPath.Trim(),
            });
        }
    }

    private void ExitOverlay()
    {
        PeekingTile = null;
        IsPickingApp = false;
    }

    private void OpenPicker()
    {
        if (watchedApps.Count >= MaxTiles)
        {
            return;
        }

        RefreshAvailableApps();
        IsPickingApp = true;
    }

    private void RefreshAvailableApps()
    {
        var watchedKeys = new HashSet<string>(watchedApps.Select(w => w.Key), StringComparer.Ordinal);
        var candidates = catalog.LoadCandidates();

        AvailableApps.Clear();
        foreach (var candidate in candidates)
        {
            if (candidate.Icon is not null && !candidateIconsByKey.ContainsKey(candidate.CanonicalKey))
            {
                candidateIconsByKey[candidate.CanonicalKey] = candidate.Icon;
            }

            if (!watchedKeys.Contains(candidate.CanonicalKey))
            {
                AvailableApps.Add(candidate);
            }
        }

        OnPropertyChanged(nameof(HasAvailableApps));
    }

    private void AddWatchedApp(NotificationAppCandidate? candidate)
    {
        if (candidate is null)
        {
            return;
        }

        IsPickingApp = false;

        if (watchedApps.Count >= MaxTiles
            || watchedApps.Any(w => string.Equals(w.Key, candidate.CanonicalKey, StringComparison.Ordinal)))
        {
            return;
        }

        if (candidate.Icon is not null)
        {
            candidateIconsByKey[candidate.CanonicalKey] = candidate.Icon;
        }

        watchedApps.Add(new WatchedAppSetting
        {
            Key = candidate.CanonicalKey,
            DisplayName = candidate.DisplayName,
            AppUserModelId = candidate.AppUserModelId,
            ExecutablePath = candidate.ExecutablePath,
            IconPath = candidate.IconPath,
        });

        OnPropertyChanged(nameof(HasNoWatchedApps));
        RebuildTiles();
        WatchedAppsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RemoveWatchedApp(GeneralSpaceTileViewModel? tile)
    {
        if (tile is null || tile.IsAddTile)
        {
            return;
        }

        var removed = watchedApps.RemoveAll(w => string.Equals(w.Key, tile.CanonicalKey, StringComparison.Ordinal));
        if (removed == 0)
        {
            return;
        }

        removedAgentKeys.Add(tile.CanonicalKey);

        if (PeekingTile is not null && string.Equals(PeekingTile.CanonicalKey, tile.CanonicalKey, StringComparison.Ordinal))
        {
            PeekingTile = null;
        }

        OnPropertyChanged(nameof(HasNoWatchedApps));
        RebuildTiles();
        WatchedAppsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleHooks(GeneralSpaceTileViewModel? tile)
    {
        if (tile is null || tile.IsAddTile || !hookController.SupportsHooks(tile.CanonicalKey))
        {
            return;
        }

        var ok = hookController.IsConnected(tile.CanonicalKey)
            ? hookController.Disconnect(tile.CanonicalKey, out var err)
            : hookController.Connect(tile.CanonicalKey, out err);

        LastHookError = ok ? null : err;
        RebuildTiles();
    }

    private void ClickTile(GeneralSpaceTileViewModel? tile)
    {
        if (tile is null)
        {
            return;
        }

        if (tile.IsAddTile)
        {
            OpenPicker();
            return;
        }

        if (tile.HasListItems)
        {
            PeekingTile = tile;
            return;
        }

        var targetHwnd = tile.Hwnd != IntPtr.Zero
            ? tile.Hwnd
            : tile.IsClaudeTile
                ? recentApps.FindBestClaudeHostWindow(null)
                : null;

        ActivateTarget(targetHwnd, tile.ExecutablePath, tile.AppUserModelId);
    }

    /// <summary>
    /// Opens the session list of <paramref name="agentKey"/>'s tile (used when the island's
    /// AI pill or peek is clicked). Returns false, leaving the grid as it is, when that agent
    /// has no tile or nothing to list.
    /// </summary>
    public bool OpenAgentList(string? agentKey)
    {
        var tile = Tiles.FirstOrDefault(t =>
            !t.IsAddTile && string.Equals(t.CanonicalKey, agentKey, StringComparison.Ordinal));
        if (tile is not { HasListItems: true })
        {
            return false;
        }

        PeekingTile = tile;
        return true;
    }

    private void OpenPeekingApp()
    {
        var tile = PeekingTile;
        if (tile is null)
        {
            return;
        }

        var targetHwnd = ResolveTileHwndForOpen(tile, preferredSession: null);
        ActivateTarget(targetHwnd, tile.ExecutablePath, tile.AppUserModelId);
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
        ActivateTarget(targetHwnd, tile.ExecutablePath, tile.AppUserModelId);

        uint? notificationToDismiss = null;
        if (item.NotificationId is { } notifId)
        {
            notificationToDismiss = notifId;
            optimisticallyDismissedIds.Add(notifId);
        }

        if (item.ClaudeSession is { Status: ClaudeSessionStatus.Done } session)
        {
            unreadFinishedSessionKeys.Remove(SessionKey(session));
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
        if (item is null || !item.CanDismiss)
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
            var key = SessionKey(session);
            seenCompletedCounts.Remove(key);
            unreadFinishedSessionKeys.Remove(key);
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
                unreadFinishedSessionKeys.Remove(SessionKey(session));
            }
        }

        PeekingTile = null;

        foreach (var id in notificationIds)
        {
            notifications.Dismiss(id);
        }

        RebuildTiles();
    }

    private IntPtr? ResolveTileHwndForOpen(GeneralSpaceTileViewModel tile, ClaudeSessionViewModel? preferredSession)
    {
        if (tile.Hwnd != IntPtr.Zero)
        {
            return tile.Hwnd;
        }

        if (tile.IsClaudeTile)
        {
            var projectName = preferredSession?.ProjectName
                ?? tile.PeekItems
                    .FirstOrDefault(static p => p.ClaudeSession is not null)
                    ?.ClaudeSession
                    ?.ProjectName;
            return recentApps.FindBestClaudeHostWindow(projectName);
        }

        return null;
    }

    private void ActivateTarget(IntPtr? hwnd, string? executablePath, string? appUserModelId)
    {
        if (hwnd is { } validHwnd && validHwnd != IntPtr.Zero)
        {
            // Raise before Win32 activation so IslandWindow suppresses restoring the prior foreground window.
            WindowActivated?.Invoke(this, EventArgs.Empty);
            activator.Activate(validHwnd);
            return;
        }

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            WindowActivated?.Invoke(this, EventArgs.Empty);
            try
            {
                launcher.Start(executablePath, null);
                return;
            }
            catch (Win32Exception)
            {
                // Executable moved or unavailable; fall through to AUMID if we have one.
            }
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

        // Only cherry-picked watched apps appear in General Space.
        var drafts = new Dictionary<string, TileDraft>(watchedApps.Count, StringComparer.Ordinal);
        for (var i = 0; i < watchedApps.Count; i++)
        {
            var watched = watchedApps[i];
            drafts[watched.Key] = new TileDraft(watched, i);
        }

        // Before matching notifications and windows, so a temporary tile gets its icon and window too.
        var temporaryCount = AddTemporaryAgentDrafts(drafts);

        foreach (var item in currentNotifications)
        {
            if (optimisticallyDismissedIds.Contains(item.Id))
            {
                continue;
            }

            var key = AppTileMatcher.CanonicalKey(item.AppName, item.AppUserModelId);
            if (drafts.TryGetValue(key, out var draft))
            {
                draft.Notifications.Add(item);
            }
        }

        foreach (var app in recentApps.Current)
        {
            var key = AppTileMatcher.CanonicalKey(app.DisplayName, null, app.ProcessName);
            if (!drafts.TryGetValue(key, out var draft))
            {
                continue;
            }

            draft.FallbackRecentIcon ??= app.Icon;
            if (draft.RecentApp is null || app.LastFocusedAt > draft.RecentApp.LastFocusedAt)
            {
                draft.RecentApp = app;
            }
        }

        MergeAiSessions(drafts);

        var built = new List<GeneralSpaceTileViewModel>(drafts.Count + 1);
        foreach (var draft in drafts.Values)
        {
            built.Add(BuildTile(draft));
        }

        built.Sort(CompareTiles);

        // The grid is 3x2: the Add tile only gets a slot that a temporary tile isn't using.
        if (watchedApps.Count + temporaryCount < MaxTiles)
        {
            built.Add(GeneralSpaceTileViewModel.CreateAddTile());
        }

        Tiles.Clear();
        foreach (var tile in built)
        {
            Tiles.Add(tile);
        }

        if (PeekingTile is not null)
        {
            var refreshed = built.FirstOrDefault(
                t => !t.IsAddTile && string.Equals(t.CanonicalKey, PeekingTile.CanonicalKey, StringComparison.Ordinal));
            // Stay open while there is still something listed (e.g. only working sessions left).
            PeekingTile = refreshed is { HasListItems: true } ? refreshed : null;
        }
    }

    /// <summary>
    /// Adds a temporary draft for each AI agent that has a listable session but isn't one of
    /// the user's General apps, newest first, only into free grid slots. Returns how many.
    /// </summary>
    private int AddTemporaryAgentDrafts(Dictionary<string, TileDraft> drafts)
    {
        // A removed agent with nothing left to list may get a temporary tile again later.
        removedAgentKeys.RemoveWhere(key => !claude.Sessions.Any(s => s.AgentKey == key && IsListable(s)));

        var freeSlots = MaxTiles - watchedApps.Count;
        if (freeSlots <= 0)
        {
            return 0;
        }

        var added = 0;
        foreach (var session in claude.Sessions.Where(IsListable).OrderByDescending(s => s.UpdatedAt))
        {
            if (added >= freeSlots
                || drafts.ContainsKey(session.AgentKey)
                || removedAgentKeys.Contains(session.AgentKey)
                || session.AgentKey.Length == 0)
            {
                continue;
            }

            var setting = new WatchedAppSetting { Key = session.AgentKey, DisplayName = session.AgentDisplayName };
            drafts[session.AgentKey] = new TileDraft(setting, watchedApps.Count + added, isTemporary: true);
            added++;
        }

        return added;
    }

    /// <summary>Sessions shown in a tile's list: needs you, working, or finished and not yet seen.</summary>
    private bool IsListable(ClaudeSessionViewModel session) =>
        session.Status is ClaudeSessionStatus.NeedsYou or ClaudeSessionStatus.Working
        || session.PendingPermissions.Count > 0
        || (session.Status == ClaudeSessionStatus.Done && unreadFinishedSessionKeys.Contains(SessionKey(session)));

    private void MergeAiSessions(Dictionary<string, TileDraft> drafts)
    {
        foreach (var session in claude.Sessions)
        {
            if (!drafts.TryGetValue(session.AgentKey, out var draft))
            {
                continue;
            }

            if (session.Status == ClaudeSessionStatus.Working)
            {
                draft.HasWorkingAiSession = true;
                if (session.UpdatedAt > draft.LatestWorkingAiAt)
                {
                    draft.LatestWorkingAiAt = session.UpdatedAt;
                }
            }

            if (IsListable(session))
            {
                draft.ListedAiSessions.Add(session);
            }
        }
    }

    private GeneralSpaceTileViewModel BuildTile(TileDraft draft)
    {
        draft.Notifications.Sort((a, b) => b.CreatedAt.CompareTo(a.CreatedAt));

        var peekItems = new List<GeneralPeekItemViewModel>(
            draft.ListedAiSessions.Count + draft.Notifications.Count);
        foreach (var session in draft.ListedAiSessions)
        {
            // One row per pending request, before the session's own row.
            for (var i = 0; i < session.PendingPermissions.Count; i++)
            {
                peekItems.Add(GeneralPeekItemViewModel.FromPermissionRequest(session, session.PendingPermissions[i], i));
            }

            peekItems.Add(GeneralPeekItemViewModel.FromClaudeSession(session));
        }

        string? notifAumid = null;
        ImageSource? notificationIcon = null;
        foreach (var notification in draft.Notifications)
        {
            peekItems.Add(GeneralPeekItemViewModel.FromNotification(notification));
            if (notifAumid is null && !string.IsNullOrWhiteSpace(notification.AppUserModelId))
            {
                notifAumid = notification.AppUserModelId.Trim();
            }

            notificationIcon ??= DecodeIcon(notification.AppIconBytes);
        }

        peekItems.Sort(ComparePeekItems);

        var isClaudeTile = string.Equals(draft.CanonicalKey, ClaudeCanonicalKey, StringComparison.Ordinal);
        var displayName = !string.IsNullOrWhiteSpace(draft.Setting.DisplayName)
            ? draft.Setting.DisplayName
            : draft.RecentApp?.DisplayName ?? draft.CanonicalKey;

        var exePath = !string.IsNullOrWhiteSpace(draft.RecentApp?.ExecutablePath)
            ? draft.RecentApp!.ExecutablePath
            : draft.Setting.ExecutablePath;
        var aumid = !string.IsNullOrWhiteSpace(draft.Setting.AppUserModelId)
            ? draft.Setting.AppUserModelId
            : notifAumid;

        var icon = draft.RecentApp?.Icon
            ?? draft.FallbackRecentIcon
            ?? notificationIcon
            ?? LookupExeIcon(exePath)
            ?? LookupCandidateIcon(draft.CanonicalKey)
            ?? LookupExeIcon(draft.Setting.IconPath)
            ?? LookupAumidIcon(aumid);

        var hwnd = draft.RecentApp?.Hwnd ?? IntPtr.Zero;
        var supportsHooks = hookController.SupportsHooks(draft.CanonicalKey);
        var hooksConnected = supportsHooks && hookController.IsConnected(draft.CanonicalKey);

        DateTimeOffset sortTimestamp = DateTimeOffset.MinValue;
        for (var i = 0; i < peekItems.Count; i++)
        {
            // Only badge items order badged tiles; a busy working session mustn't make its tile jump around.
            if (!peekItems[i].IsWorking && !peekItems[i].IsPermissionRequest && peekItems[i].Timestamp > sortTimestamp)
            {
                sortTimestamp = peekItems[i].Timestamp;
            }
        }

        var tooltipText = BuildTooltip(draft, displayName, supportsHooks, hooksConnected);

        return new GeneralSpaceTileViewModel(
            canonicalKey: draft.CanonicalKey,
            displayName: displayName,
            icon: icon,
            isWorking: draft.HasWorkingAiSession,
            hwnd: hwnd,
            appUserModelId: aumid,
            executablePath: exePath,
            isClaudeTile: isClaudeTile,
            supportsLiveHooks: supportsHooks,
            areHooksConnected: hooksConnected,
            pickedOrder: draft.PickedOrder,
            sortTimestamp: sortTimestamp,
            peekItems: peekItems,
            tooltipText: tooltipText,
            isTemporary: draft.IsTemporary);
    }

    private static string BuildTooltip(TileDraft draft, string displayName, bool supportsHooks, bool hooksConnected)
    {
        var baseText = !string.IsNullOrWhiteSpace(draft.RecentApp?.WindowTitle)
            ? draft.RecentApp!.WindowTitle.Trim()
            : displayName;

        if (!supportsHooks)
        {
            return baseText;
        }

        return hooksConnected
            ? $"{baseText} (live AI hooks connected)"
            : $"{baseText} (right-click to connect live AI hooks)";
    }

    private ImageSource? LookupCandidateIcon(string canonicalKey) =>
        candidateIconsByKey.TryGetValue(canonicalKey, out var cached) ? cached : null;

    private ImageSource? LookupExeIcon(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        if (exeIconsByPath.TryGetValue(exePath, out var cached))
        {
            return cached;
        }

        var loaded = fileIconFor(exePath);
        exeIconsByPath[exePath] = loaded;
        return loaded;
    }

    private ImageSource? LookupAumidIcon(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid))
        {
            return null;
        }

        if (aumidIconsById.TryGetValue(aumid, out var cached))
        {
            return cached;
        }

        var loaded = aumidIconFor(aumid);
        aumidIconsById[aumid] = loaded;
        return loaded;
    }

    private static int CompareTiles(GeneralSpaceTileViewModel a, GeneralSpaceTileViewModel b)
    {
        var badgeCmp = b.HasBadge.CompareTo(a.HasBadge);
        if (badgeCmp != 0)
        {
            return badgeCmp;
        }

        if (a.HasBadge && b.HasBadge)
        {
            var timeCmp = b.SortTimestamp.CompareTo(a.SortTimestamp);
            if (timeCmp != 0)
            {
                return timeCmp;
            }
        }

        return a.PickedOrder.CompareTo(b.PickedOrder);
    }

    private static int ComparePeekItems(GeneralPeekItemViewModel a, GeneralPeekItemViewModel b)
    {
        var rankCmp = a.SortRank.CompareTo(b.SortRank);
        if (rankCmp != 0)
        {
            return rankCmp;
        }

        var timeCmp = b.Timestamp.CompareTo(a.Timestamp);
        if (timeCmp != 0)
        {
            return timeCmp;
        }

        var groupCmp = string.Compare(a.GroupKey, b.GroupKey, StringComparison.Ordinal);
        if (groupCmp != 0)
        {
            return groupCmp;
        }

        var partCmp = a.GroupPart.CompareTo(b.GroupPart);
        if (partCmp != 0)
        {
            return partCmp;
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
                    var key = SessionKey(removed);
                    seenCompletedCounts.Remove(key);
                    unreadFinishedSessionKeys.Remove(key);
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

        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(ClaudeSessionViewModel.Status) or nameof(ClaudeSessionViewModel.CompletedCount))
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
            session.PendingPermissions.CollectionChanged += OnClaudePendingPermissionsChanged;
        }
    }

    private void UnobserveClaudeSession(ClaudeSessionViewModel session)
    {
        if (observedClaudeSessions.Remove(session))
        {
            session.PropertyChanged -= OnClaudeSessionPropertyChanged;
            session.PendingPermissions.CollectionChanged -= OnClaudePendingPermissionsChanged;
        }
    }

    // A request arrived or was answered: its row must appear or go away.
    private void OnClaudePendingPermissionsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RebuildTiles();

    private void SyncAllObservedClaudeSessions()
    {
        var currentSessions = new HashSet<ClaudeSessionViewModel>(claude.Sessions);
        foreach (var stale in observedClaudeSessions.Where(s => !currentSessions.Contains(s)).ToList())
        {
            UnobserveClaudeSession(stale);
        }

        var currentKeys = new HashSet<string>(claude.Sessions.Select(SessionKey), StringComparer.Ordinal);
        foreach (var staleKey in seenCompletedCounts.Keys.Where(k => !currentKeys.Contains(k)).ToList())
        {
            seenCompletedCounts.Remove(staleKey);
        }
        unreadFinishedSessionKeys.RemoveWhere(id => !currentKeys.Contains(id));

        foreach (var session in claude.Sessions)
        {
            if (observedClaudeSessions.Add(session))
            {
                session.PropertyChanged += OnClaudeSessionPropertyChanged;
                session.PendingPermissions.CollectionChanged += OnClaudePendingPermissionsChanged;
                TrackClaudeStatusTransition(session);
            }
        }
    }

    private void TrackClaudeStatusTransition(ClaudeSessionViewModel session)
    {
        var key = SessionKey(session);
        if (session.Status == ClaudeSessionStatus.Working)
        {
            unreadFinishedSessionKeys.Remove(key);
        }

        var seen = seenCompletedCounts.GetValueOrDefault(key, 0);
        if (session.CompletedCount > seen)
        {
            seenCompletedCounts[key] = session.CompletedCount;
            if (session.Status == ClaudeSessionStatus.Done)
            {
                unreadFinishedSessionKeys.Add(key);
            }
        }
    }

    private static string SessionKey(ClaudeSessionViewModel session) =>
        $"{session.AgentKey}\0{session.SessionId}";
}
