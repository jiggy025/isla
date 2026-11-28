using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.General;

/// <summary>
/// One deduplicated app tile in General Space's 3x2 grid, combining any open window,
/// Windows notifications, and Claude Code sessions that map to the same canonical app key.
/// </summary>
public sealed class GeneralSpaceTileViewModel : ObservableObject
{
    public GeneralSpaceTileViewModel(
        string canonicalKey,
        string displayName,
        ImageSource? icon,
        bool isWorking,
        IntPtr hwnd,
        string? appUserModelId,
        bool isClaudeTile,
        DateTimeOffset sortTimestamp,
        IReadOnlyList<GeneralPeekItemViewModel> peekItems,
        string tooltipText)
    {
        CanonicalKey = canonicalKey;
        DisplayName = displayName;
        Icon = icon;
        IsWorking = isWorking;
        Hwnd = hwnd;
        AppUserModelId = appUserModelId;
        IsClaudeTile = isClaudeTile;
        SortTimestamp = sortTimestamp;
        PeekItems = peekItems;
        BadgeCount = peekItems.Count;
        BadgeText = AppTileMatcher.FormatBadge(BadgeCount);
        TooltipText = tooltipText;
    }

    public string CanonicalKey { get; }
    public string DisplayName { get; }
    public ImageSource? Icon { get; }
    public bool HasIcon => Icon is not null;
    public int BadgeCount { get; }
    public string BadgeText { get; }
    public bool HasBadge => BadgeCount > 0;
    public bool IsWorking { get; }
    public bool ShowWorkingDot => IsWorking && !HasBadge;
    public IntPtr Hwnd { get; }
    public string? AppUserModelId { get; }
    public bool IsClaudeTile { get; }
    public DateTimeOffset SortTimestamp { get; }
    public IReadOnlyList<GeneralPeekItemViewModel> PeekItems { get; }
    public string TooltipText { get; }
}
