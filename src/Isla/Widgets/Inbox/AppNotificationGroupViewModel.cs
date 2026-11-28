using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.Inbox;

/// <summary>Notifications grouped under one sending app, newest first.</summary>
public sealed class AppNotificationGroupViewModel : ObservableObject
{
    public AppNotificationGroupViewModel(
        string groupKey,
        string appName,
        string appUserModelId,
        IEnumerable<NotificationRowViewModel> initialItems)
    {
        GroupKey = groupKey;
        this.appName = appName;
        AppUserModelId = appUserModelId;

        foreach (var item in initialItems)
        {
            Items.Add(item);
        }

        RefreshMetadata();
    }

    internal string GroupKey { get; }

    private string appName;
    public string AppName { get => appName; private set => SetProperty(ref appName, value); }

    public string AppUserModelId { get; }

    private ImageSource? icon;
    public ImageSource? Icon
    {
        get => icon;
        private set
        {
            if (SetProperty(ref icon, value))
            {
                OnPropertyChanged(nameof(HasIcon));
            }
        }
    }

    public bool HasIcon => Icon is not null;

    private int count;
    public int Count { get => count; private set => SetProperty(ref count, value); }

    private DateTimeOffset latestAt;
    public DateTimeOffset LatestAt { get => latestAt; private set => SetProperty(ref latestAt, value); }

    public ObservableCollection<NotificationRowViewModel> Items { get; } = [];

    internal void InsertSorted(NotificationRowViewModel row)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (row.CreatedAt >= Items[i].CreatedAt)
            {
                Items.Insert(i, row);
                RefreshMetadata();
                return;
            }
        }

        Items.Add(row);
        RefreshMetadata();
    }

    internal bool RemoveItem(NotificationRowViewModel row)
    {
        if (!Items.Remove(row))
        {
            return false;
        }

        RefreshMetadata();
        return true;
    }

    private void RefreshMetadata()
    {
        Count = Items.Count;
        if (Items.Count == 0)
        {
            LatestAt = default;
            Icon = null;
            return;
        }

        var newest = Items[0];
        var latest = newest.CreatedAt;
        ImageSource? firstIcon = null;
        foreach (var item in Items)
        {
            if (item.CreatedAt > latest)
            {
                latest = item.CreatedAt;
                newest = item;
            }

            firstIcon ??= item.Icon;
        }

        LatestAt = latest;
        Icon = firstIcon;
        if (!string.IsNullOrWhiteSpace(newest.AppName))
        {
            AppName = newest.AppName;
        }
    }
}
