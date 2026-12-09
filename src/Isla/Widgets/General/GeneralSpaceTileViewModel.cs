using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.General;

/// <summary>
/// One tile in General Space's 3x2 grid: either a user-cherry-picked watched app
/// (combining its live window, Windows notifications, and matching AI sessions)
/// or the trailing "+" Add tile when fewer than 6 apps are watched.
/// </summary>
public sealed class GeneralSpaceTileViewModel : ObservableObject
{
    public const string AddTileKey = "+add";

    public GeneralSpaceTileViewModel(
        string canonicalKey,
        string displayName,
        ImageSource? icon,
        bool isWorking,
        IntPtr hwnd,
        string? appUserModelId,
        string? executablePath,
        bool isClaudeTile,
        bool supportsLiveHooks,
        bool areHooksConnected,
        int pickedOrder,
        DateTimeOffset sortTimestamp,
        IReadOnlyList<GeneralPeekItemViewModel> peekItems,
        string tooltipText,
        bool isAddTile = false,
        bool isTemporary = false)
    {
        IsTemporary = isTemporary;
        CanonicalKey = canonicalKey;
        DisplayName = displayName;
        Icon = icon;
        IsWorking = isWorking;
        Hwnd = hwnd;
        AppUserModelId = appUserModelId;
        ExecutablePath = executablePath;
        IsClaudeTile = isClaudeTile;
        SupportsLiveHooks = supportsLiveHooks;
        AreHooksConnected = areHooksConnected;
        PickedOrder = pickedOrder;
        SortTimestamp = sortTimestamp;
        PeekItems = peekItems;
        // Working sessions without a pending request are listed but don't count: the badge means "something to look at".
        BadgeCount = peekItems.Count(p => p.CountsTowardBadge);
        BadgeText = AppTileMatcher.FormatBadge(BadgeCount);
        TooltipText = tooltipText;
        IsAddTile = isAddTile;
    }

    public static GeneralSpaceTileViewModel CreateAddTile() =>
        new(
            canonicalKey: AddTileKey,
            displayName: "Add",
            icon: null,
            isWorking: false,
            hwnd: IntPtr.Zero,
            appUserModelId: null,
            executablePath: null,
            isClaudeTile: false,
            supportsLiveHooks: false,
            areHooksConnected: false,
            pickedOrder: int.MaxValue,
            sortTimestamp: DateTimeOffset.MinValue,
            peekItems: Array.Empty<GeneralPeekItemViewModel>(),
            tooltipText: "Add an app to General Space",
            isAddTile: true);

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
    public string? ExecutablePath { get; }
    public bool IsClaudeTile { get; }
    public bool SupportsLiveHooks { get; }
    public bool AreHooksConnected { get; }
    public string ToggleHooksMenuText => AreHooksConnected
        ? "Disconnect live AI hooks"
        : "Connect live AI hooks";
    public int PickedOrder { get; }
    public DateTimeOffset SortTimestamp { get; }
    public IReadOnlyList<GeneralPeekItemViewModel> PeekItems { get; }
    public string TooltipText { get; }
    public bool IsAddTile { get; }

    /// <summary>
    /// Shown only while an AI agent you haven't added has a session to list; never saved,
    /// and it disappears once that agent's sessions are gone.
    /// </summary>
    public bool IsTemporary { get; }

    /// <summary>True when clicking the tile should open its list (alerts or working sessions).</summary>
    public bool HasListItems => PeekItems.Count > 0;

    /// <summary>A tile the user added: it gets the right-click menu (remove, hooks).</summary>
    public bool IsWatchedTile => !IsAddTile && !IsTemporary;
}
