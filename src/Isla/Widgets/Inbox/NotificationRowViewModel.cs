using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.Inbox;

/// <summary>One Windows toast notification row inside an app group or peek card.</summary>
public sealed class NotificationRowViewModel : ObservableObject
{
    public NotificationRowViewModel(
        uint id,
        string appName,
        string appUserModelId,
        string title,
        string body,
        DateTimeOffset createdAt,
        ImageSource? icon)
    {
        Id = id;
        AppName = appName;
        AppUserModelId = appUserModelId;
        Title = title;
        Body = body;
        CreatedAt = createdAt;
        Icon = icon;
    }

    public NotificationRowViewModel(NotificationItem item, ImageSource? icon)
        : this(
            item.Id,
            item.AppName,
            item.AppUserModelId,
            item.Title,
            item.Body,
            item.CreatedAt,
            icon)
    {
    }

    public uint Id { get; }
    public string AppName { get; }
    public string AppUserModelId { get; }
    public string Title { get; }
    public string Body { get; }
    public DateTimeOffset CreatedAt { get; }
    public ImageSource? Icon { get; }
    private string ageText = "";
    /// <summary>
    /// "5m ago" etc. Stored (not a converter on <see cref="CreatedAt"/>) so that
    /// <see cref="RefreshAge"/> can raise PropertyChanged as time passes.
    /// </summary>
    public string AgeText { get => ageText; private set => SetProperty(ref ageText, value); }

    public void RefreshAge(DateTimeOffset now) => AgeText = TimeAgo.Format(CreatedAt, now);

    public bool HasBody => !string.IsNullOrWhiteSpace(Body);
    public bool HasIcon => Icon is not null;
}
