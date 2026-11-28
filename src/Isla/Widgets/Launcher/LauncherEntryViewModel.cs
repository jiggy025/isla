using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Isla.Settings;

namespace Isla.Widgets.Launcher;

/// <summary>One button in the launcher grid.</summary>
public sealed class LauncherEntryViewModel : ObservableObject
{
    public LauncherEntryViewModel(LauncherItem item, bool isAvailable)
    {
        Item = item;
        IsAvailable = isAvailable;
    }

    public LauncherItem Item { get; }
    public string Name => Item.Name;
    public string Target => Item.Target;

    /// <summary>False when the file/folder no longer exists: shown greyed out.</summary>
    public bool IsAvailable { get; }

    private ImageSource? icon;
    public ImageSource? Icon { get => icon; set => SetProperty(ref icon, value); }
}
