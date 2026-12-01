using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Settings;
using Isla.Widgets.ClockBattery;

namespace Isla.Widgets.Inbox;

/// <summary>
/// Displays live Windows toast notifications grouped by app and requests a
/// brief peek for newly arriving notifications unless Do Not Disturb is active.
/// </summary>
public sealed class InboxWidgetViewModel : ObservableObject, IWidget, IPeekSource
{
    private sealed class IconBox(ImageSource? image)
    {
        public ImageSource? Image { get; } = image;
    }

    private readonly INotificationSource source;
    private readonly IDoNotDisturbProvider dnd;
    private readonly Func<byte[], ImageSource?> decodeIcon;
    private readonly Action? hideWidget;
    private readonly IClock clock;
    private readonly ConditionalWeakTable<byte[], IconBox> iconCache = new();

    /// <param name="clock">"What time is it" for the "x ago" labels; tests pass a fake one.</param>
    public InboxWidgetViewModel(
        INotificationSource source,
        IDoNotDisturbProvider dnd,
        Func<byte[], ImageSource?> decodeIcon,
        Action openPrivacySettings,
        Action? hideWidget = null,
        IClock? clock = null)
    {
        this.clock = clock ?? new SystemClock();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(dnd);
        ArgumentNullException.ThrowIfNull(decodeIcon);
        ArgumentNullException.ThrowIfNull(openPrivacySettings);

        this.source = source;
        this.dnd = dnd;
        this.decodeIcon = decodeIcon;
        this.hideWidget = hideWidget;
        accessStatus = source.AccessStatus;

        OpenCommand = new RelayCommand<NotificationRowViewModel>(Open);
        DismissCommand = new RelayCommand<NotificationRowViewModel>(Dismiss);
        DismissGroupCommand = new RelayCommand<AppNotificationGroupViewModel>(DismissGroup);
        ClearAllCommand = new RelayCommand(ClearAll);
        RequestAccessCommand = new AsyncRelayCommand(RequestAccessAsync);
        OpenPrivacySettingsCommand = new RelayCommand(openPrivacySettings);
        HideWidgetCommand = new RelayCommand(() => this.hideWidget?.Invoke());

        this.source.Changed += (_, _) => RefreshFromSource();
        this.source.Added += (_, item) => OnAdded(item);

        RefreshFromSource();
    }

    public string Id => WidgetIds.Inbox;
    public string Title => "Inbox";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;

    public event EventHandler? PeekRequested;

    public ObservableCollection<AppNotificationGroupViewModel> Groups { get; } = [];

    private bool isPeekingEnabled = true;
    public bool IsPeekingEnabled { get => isPeekingEnabled; set => SetProperty(ref isPeekingEnabled, value); }

    private NotificationAccessStatus accessStatus;
    public NotificationAccessStatus AccessStatus
    {
        get => accessStatus;
        private set
        {
            if (SetProperty(ref accessStatus, value))
            {
                OnPropertyChanged(nameof(NeedsIdentity));
                OnPropertyChanged(nameof(IsAccessDenied));
                OnPropertyChanged(nameof(IsAllowed));
                OnPropertyChanged(nameof(IsUnavailable));
                OnPropertyChanged(nameof(ShowEmptyState));
                OnPropertyChanged(nameof(ShowNotifications));
            }
        }
    }

    public bool NeedsIdentity => AccessStatus == NotificationAccessStatus.NeedsIdentity;
    public bool CanHideWidget => hideWidget is not null;
    public bool IsAccessDenied => AccessStatus == NotificationAccessStatus.Denied;
    public bool IsAllowed => AccessStatus == NotificationAccessStatus.Allowed;
    public bool IsUnavailable => AccessStatus == NotificationAccessStatus.Unavailable;

    private bool isDoNotDisturb;
    public bool IsDoNotDisturb { get => isDoNotDisturb; private set => SetProperty(ref isDoNotDisturb, value); }

    public bool HasNotifications => TotalCount > 0;

    private int totalCount;
    public int TotalCount
    {
        get => totalCount;
        private set
        {
            if (SetProperty(ref totalCount, value))
            {
                OnPropertyChanged(nameof(HasNotifications));
                OnPropertyChanged(nameof(ShowEmptyState));
                OnPropertyChanged(nameof(ShowNotifications));
            }
        }
    }

    public bool ShowEmptyState => IsAllowed && !HasNotifications;
    public bool ShowNotifications => IsAllowed && HasNotifications;

    private NotificationRowViewModel? latestPeek;
    public NotificationRowViewModel? LatestPeek { get => latestPeek; private set => SetProperty(ref latestPeek, value); }

    public IRelayCommand<NotificationRowViewModel> OpenCommand { get; }
    public IRelayCommand<NotificationRowViewModel> DismissCommand { get; }
    public IRelayCommand<AppNotificationGroupViewModel> DismissGroupCommand { get; }
    public IRelayCommand ClearAllCommand { get; }
    public IAsyncRelayCommand RequestAccessCommand { get; }
    public IRelayCommand OpenPrivacySettingsCommand { get; }
    public IRelayCommand HideWidgetCommand { get; }

    private void RefreshFromSource()
    {
        AccessStatus = source.AccessStatus;
        IsDoNotDisturb = dnd.IsDoNotDisturbActive();
        RebuildGroups(source.Current);
    }

    private void RebuildGroups(IReadOnlyList<NotificationItem> items)
    {
        var grouped = items
            .GroupBy(item => GroupKeyFor(item.AppUserModelId, item.AppName), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var rows = g
                    .OrderByDescending(i => i.CreatedAt)
                    .Select(CreateRow)
                    .ToList();
                var newest = rows[0];
                return new AppNotificationGroupViewModel(
                    g.Key,
                    DisplayAppName(newest.AppName, newest.AppUserModelId),
                    newest.AppUserModelId,
                    rows);
            })
            .OrderByDescending(g => g.LatestAt)
            .ToList();

        Groups.Clear();
        foreach (var group in grouped)
        {
            Groups.Add(group);
        }

        TotalCount = items.Count;

        if (LatestPeek is not null)
        {
            LatestPeek = FindRowById(LatestPeek.Id);
        }
    }

    private void OnAdded(NotificationItem item)
    {
        IsDoNotDisturb = dnd.IsDoNotDisturbActive();

        var row = FindRowById(item.Id);
        if (row is null)
        {
            row = CreateRow(item);
            InsertRowIntoGroups(row);
        }

        if (IsPeekingEnabled && !IsDoNotDisturb)
        {
            LatestPeek = row;
            PeekRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Open(NotificationRowViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        source.OpenApp(item.AppUserModelId);
    }

    private void Dismiss(NotificationRowViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        RemoveRowFromGroups(item);
        if (LatestPeek?.Id == item.Id)
        {
            LatestPeek = null;
        }

        source.Dismiss(item.Id);
    }

    private void DismissGroup(AppNotificationGroupViewModel? group)
    {
        if (group is null)
        {
            return;
        }

        var ids = group.Items.Select(i => i.Id).ToList();
        if (LatestPeek is not null && ids.Contains(LatestPeek.Id))
        {
            LatestPeek = null;
        }

        Groups.Remove(group);
        UpdateTotalCount();

        foreach (var id in ids)
        {
            source.Dismiss(id);
        }
    }

    private void ClearAll()
    {
        var ids = Groups.SelectMany(g => g.Items).Select(i => i.Id).ToList();
        LatestPeek = null;
        Groups.Clear();
        UpdateTotalCount();

        foreach (var id in ids)
        {
            source.Dismiss(id);
        }
    }

    private async Task RequestAccessAsync()
    {
        await source.RequestAccessAsync();
        RefreshFromSource();
    }

    private NotificationRowViewModel CreateRow(NotificationItem item)
    {
        var row = new NotificationRowViewModel(item, DecodeIcon(item.AppIconBytes));
        row.RefreshAge(clock.Now); // toasts can already be old when they reach us
        return row;
    }

    /// <summary>
    /// Re-words every "x ago" label for the current time. App calls this on a
    /// timer while there are notifications; time passing alone doesn't update the screen.
    /// </summary>
    public void RefreshAges()
    {
        var now = clock.Now;
        foreach (var group in Groups)
        {
            foreach (var row in group.Items)
            {
                row.RefreshAge(now);
            }
        }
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

    private void InsertRowIntoGroups(NotificationRowViewModel row)
    {
        var key = GroupKeyFor(row.AppUserModelId, row.AppName);
        var existing = FindGroupByKey(key);
        if (existing is not null)
        {
            existing.InsertSorted(row);
            MoveGroupSorted(existing);
        }
        else
        {
            var group = new AppNotificationGroupViewModel(
                key,
                DisplayAppName(row.AppName, row.AppUserModelId),
                row.AppUserModelId,
                [row]);
            InsertGroupSorted(group);
        }

        UpdateTotalCount();
    }

    private void RemoveRowFromGroups(NotificationRowViewModel item)
    {
        foreach (var group in Groups)
        {
            if (group.RemoveItem(item))
            {
                if (group.Count == 0)
                {
                    Groups.Remove(group);
                }
                else
                {
                    MoveGroupSorted(group);
                }

                UpdateTotalCount();
                return;
            }
        }
    }

    private void InsertGroupSorted(AppNotificationGroupViewModel group)
    {
        for (var i = 0; i < Groups.Count; i++)
        {
            if (group.LatestAt >= Groups[i].LatestAt)
            {
                Groups.Insert(i, group);
                return;
            }
        }

        Groups.Add(group);
    }

    private void MoveGroupSorted(AppNotificationGroupViewModel group)
    {
        var currentIndex = Groups.IndexOf(group);
        if (currentIndex < 0)
        {
            return;
        }

        var targetIndex = 0;
        for (var i = 0; i < Groups.Count; i++)
        {
            if (i == currentIndex)
            {
                continue;
            }

            if (Groups[i].LatestAt > group.LatestAt)
            {
                targetIndex++;
            }
        }

        if (targetIndex != currentIndex)
        {
            Groups.Move(currentIndex, targetIndex);
        }
    }

    private AppNotificationGroupViewModel? FindGroupByKey(string key)
    {
        foreach (var group in Groups)
        {
            if (string.Equals(group.GroupKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return group;
            }
        }

        return null;
    }

    private NotificationRowViewModel? FindRowById(uint id)
    {
        foreach (var group in Groups)
        {
            foreach (var row in group.Items)
            {
                if (row.Id == id)
                {
                    return row;
                }
            }
        }

        return null;
    }

    private void UpdateTotalCount()
    {
        var total = 0;
        foreach (var group in Groups)
        {
            total += group.Count;
        }

        TotalCount = total;
    }

    private static string GroupKeyFor(string appUserModelId, string appName) =>
        !string.IsNullOrWhiteSpace(appUserModelId)
            ? appUserModelId.Trim()
            : appName.Trim();

    private static string DisplayAppName(string appName, string appUserModelId) =>
        !string.IsNullOrWhiteSpace(appName) ? appName.Trim() : appUserModelId.Trim();
}
