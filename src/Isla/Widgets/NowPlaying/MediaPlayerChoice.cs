using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.NowPlaying;

/// <summary>One app in Now Playing's switcher row (shown when 2+ apps have media).</summary>
public sealed class MediaPlayerChoice(string appId, string name, ImageSource? icon) : ObservableObject
{
    public string AppId { get; } = appId;
    public string Name { get; } = name;
    public ImageSource? Icon { get; } = icon;
    public bool HasIcon => Icon is not null;

    private bool isSelected;
    /// <summary>The app Now Playing is showing and controlling.</summary>
    public bool IsSelected { get => isSelected; set => SetProperty(ref isSelected, value); }

    private bool isPlaying;
    public bool IsPlaying { get => isPlaying; set => SetProperty(ref isPlaying, value); }
}
