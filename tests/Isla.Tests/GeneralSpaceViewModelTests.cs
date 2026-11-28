using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Isla.Audio;
using Isla.Settings;
using Isla.Widgets;
using Isla.Widgets.Claude;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.General;
using Isla.Widgets.Inbox;

namespace Isla.Tests;

public sealed class GeneralSpaceViewModelTests : IDisposable
{
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private sealed class FakeBattery(BatteryStatus status) : IBatteryProvider
    {
        public event EventHandler? Changed;
        public BatteryStatus GetStatus() => status;

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeSound : ISoundPlayer
    {
        public void PlayChime() { }
        public void SetNoise(NoiseKind kind) { }
    }

    private sealed class FakeClaudeEventSource : IClaudeEventSource
    {
        public event EventHandler<ClaudeHookEvent>? EventReceived;
        public void Emit(ClaudeHookEvent evt) => EventReceived?.Invoke(this, evt);
    }

    private sealed class FakeRecentAppsTracker : IRecentAppsTracker
    {
        public List<RecentAppInfo> Items { get; } = [];
        public IReadOnlyList<RecentAppInfo> Current => Items;
        public int PruneCalls { get; private set; }
        public List<string?> HostLookupQueries { get; } = [];
        public Func<string?, IntPtr?>? HostWindowResolver { get; set; }
        public IntPtr? DefaultClaudeHostHwnd { get; set; }

        public event EventHandler? Changed;

        public void PruneClosedWindows() => PruneCalls++;

        public IntPtr? FindBestClaudeHostWindow(string? projectName)
        {
            HostLookupQueries.Add(projectName);
            return HostWindowResolver is not null
                ? HostWindowResolver(projectName)
                : DefaultClaudeHostHwnd;
        }

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeNotificationSource : INotificationSource
    {
        public NotificationAccessStatus AccessStatus { get; set; } = NotificationAccessStatus.Allowed;
        public List<NotificationItem> Items { get; } = [];
        public IReadOnlyList<NotificationItem> Current => Items;

        public List<uint> DismissedIds { get; } = [];
        public List<string> OpenedAumids { get; } = [];
        public List<string> CallLog { get; } = [];
        public bool RemoveAndRaiseChangedOnDismiss { get; set; }

        public event EventHandler? Changed;
        public event EventHandler<NotificationItem>? Added;

        public Task RequestAccessAsync() => Task.CompletedTask;

        public void Dismiss(uint id)
        {
            DismissedIds.Add(id);
            CallLog.Add($"Dismiss:{id}");
            if (RemoveAndRaiseChangedOnDismiss)
            {
                Items.RemoveAll(n => n.Id == id);
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public void OpenApp(string appUserModelId)
        {
            OpenedAumids.Add(appUserModelId);
            CallLog.Add($"OpenApp:{appUserModelId}");
        }

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public void RaiseAdded(NotificationItem item)
        {
            Items.Add(item);
            Changed?.Invoke(this, EventArgs.Empty);
            Added?.Invoke(this, item);
        }
    }

    private sealed class FakeWindowActivator : IWindowActivator
    {
        public List<IntPtr> ActivatedHwnds { get; } = [];
        public List<string> CallLog { get; } = [];
        public bool Result { get; set; } = true;

        public bool Activate(IntPtr hwnd)
        {
            ActivatedHwnds.Add(hwnd);
            CallLog.Add($"Activate:{hwnd}");
            return Result;
        }
    }

    private static readonly ImageSource DummyIcon = CreateDummyIcon();

    private static ImageSource CreateDummyIcon()
    {
        var bmp = BitmapSource.Create(
            1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 255, 255, 255, 255 }, 4);
        bmp.Freeze();
        return bmp;
    }

    private readonly CultureInfo originalCulture = CultureInfo.CurrentCulture;
    private readonly FakeClock clock = new(new DateTimeOffset(2026, 11, 28, 13, 5, 0, TimeSpan.FromHours(8)));
    private readonly FakeBattery battery = new(new BatteryStatus(false, 0, false, null));
    private readonly FakeRecentAppsTracker recentApps = new();
    private readonly FakeNotificationSource notifications = new();
    private readonly FakeClaudeEventSource claudeSource = new();
    private readonly FakeWindowActivator activator = new();

    public GeneralSpaceViewModelTests() => CultureInfo.CurrentCulture = new CultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = originalCulture;

    private (GeneralSpaceViewModel Vm, ClockBatteryWidgetViewModel Clock, ClaudeCodeWidgetViewModel Claude) CreateSut()
    {
        var clockVm = new ClockBatteryWidgetViewModel(clock, battery, []);
        var claudeVm = new ClaudeCodeWidgetViewModel(claudeSource, clock, new FakeSound(), () => false);
        var vm = new GeneralSpaceViewModel(clockVm, recentApps, notifications, claudeVm, activator, _ => DummyIcon);
        return (vm, clockVm, claudeVm);
    }

    private RecentAppInfo MakeApp(
        long hwnd,
        string processName,
        string displayName,
        int minutesOffset,
        string? windowTitle = null,
        ImageSource? icon = null) =>
        new(
            new IntPtr(hwnd),
            $@"C:\Apps\{processName}.exe",
            processName,
            displayName,
            windowTitle ?? displayName,
            clock.Now.AddMinutes(minutesOffset),
            icon ?? DummyIcon);

    private NotificationItem MakeNotif(
        uint id,
        string appName,
        string aumid,
        int minutesOffset,
        string title = "Title",
        string body = "Body",
        byte[]? iconBytes = null) =>
        new(id, appName, aumid, title, body, clock.Now.AddMinutes(minutesOffset), iconBytes);

    private ClaudeHookEvent MakeClaudeEvent(
        string sessionId,
        string eventName,
        string cwd = @"D:\work\isla",
        string? notificationType = null,
        string? toolName = null,
        string? message = null) =>
        new(sessionId, cwd, eventName, notificationType, toolName, message, clock.Now);

    [Fact]
    public void Absolute_deduplication_merges_recent_app_and_multiple_notifications_into_one_tile()
    {
        recentApps.Items.Add(MakeApp(0x10, "Discord", "Discord", 1, "General - Discord"));
        notifications.Items.Add(MakeNotif(1, "Discord", "com.squirrel.Discord.Discord", 2, "Alex", "Ping 1"));
        notifications.Items.Add(MakeNotif(2, "Discord", "Discord", 5, "Sam", "Ping 2"));

        var (vm, _, _) = CreateSut();

        var tile = Assert.Single(vm.Tiles);
        Assert.Equal("discord", tile.CanonicalKey);
        Assert.Equal("Discord", tile.DisplayName);
        Assert.Equal(2, tile.BadgeCount);
        Assert.Equal("2", tile.BadgeText);
        Assert.True(tile.HasBadge);
        Assert.Equal(new IntPtr(0x10), tile.Hwnd);
        Assert.Equal(2, tile.PeekItems.Count);
        Assert.Equal([2u, 1u], tile.PeekItems.Select(p => p.NotificationId!.Value));
    }

    [Fact]
    public void Badged_tiles_float_to_front_and_cap_at_six_slots()
    {
        // 7 recent apps (newest is app7 at +7 min, Discord is older at +1 min)
        recentApps.Items.Add(MakeApp(0x11, "Discord", "Discord", 1));
        recentApps.Items.Add(MakeApp(0x12, "Code", "VS Code", 2));
        recentApps.Items.Add(MakeApp(0x13, "chrome", "Chrome", 3));
        recentApps.Items.Add(MakeApp(0x14, "msedge", "Edge", 4));
        recentApps.Items.Add(MakeApp(0x15, "WindowsTerminal", "Terminal", 5));
        recentApps.Items.Add(MakeApp(0x16, "notepad", "Notepad", 6));
        recentApps.Items.Add(MakeApp(0x17, "obsidian", "Obsidian", 7));

        // 2 badged apps: Discord (open) at +10 min, Slack (background) at +12 min
        notifications.Items.Add(MakeNotif(10, "Discord", "com.squirrel.Discord.Discord", 10, "DM", "Hey"));
        notifications.Items.Add(MakeNotif(11, "Slack", "com.squirrel.slack.slack", 12, "#dev", "Deploy green"));

        var (vm, _, _) = CreateSut();

        Assert.Equal(6, vm.Tiles.Count);
        Assert.Equal("slack", vm.Tiles[0].CanonicalKey);
        Assert.Equal("discord", vm.Tiles[1].CanonicalKey);
        Assert.Equal(
            ["slack", "discord", "obsidian", "notepad", "windowsterminal", "edge"],
            vm.Tiles.Select(t => t.CanonicalKey));
        // Discord appeared once (never duplicated in unbadged slots)
        Assert.Equal(1, vm.Tiles.Count(t => t.CanonicalKey == "discord"));
    }

    [Fact]
    public void Clicking_unbadged_tile_activates_window_and_raises_WindowActivated()
    {
        recentApps.Items.Add(MakeApp(0x42, "Code", "VS Code", 1, "Isla - Visual Studio Code"));
        var (vm, _, _) = CreateSut();

        var events = new List<string>();
        vm.WindowActivated += (_, _) =>
        {
            events.Add("WindowActivated");
            Assert.Empty(activator.ActivatedHwnds);
        };

        var tile = Assert.Single(vm.Tiles);
        vm.ClickTileCommand.Execute(tile);

        Assert.Equal(["WindowActivated"], events);
        Assert.Equal([new IntPtr(0x42)], activator.ActivatedHwnds);
        Assert.False(vm.IsPeeking);
        Assert.Null(vm.PeekingTile);
    }

    [Fact]
    public void Clicking_badged_tile_opens_inline_peek_without_activating_window()
    {
        recentApps.Items.Add(MakeApp(0x10, "Discord", "Discord", 1));
        notifications.Items.Add(MakeNotif(1, "Discord", "com.squirrel.Discord.Discord", 2, "Alex", "Hi"));
        var (vm, _, _) = CreateSut();

        var windowActivatedCount = 0;
        vm.WindowActivated += (_, _) => windowActivatedCount++;

        var tile = Assert.Single(vm.Tiles);
        vm.ClickTileCommand.Execute(tile);

        Assert.True(vm.IsPeeking);
        Assert.Same(tile, vm.PeekingTile);
        Assert.Equal(0, windowActivatedCount);
        Assert.Empty(activator.ActivatedHwnds);
    }

    [Fact]
    public void Open_and_dismiss_in_inline_peek_sync_with_notification_source()
    {
        recentApps.Items.Add(MakeApp(0x10, "Discord", "Discord", 1));
        notifications.Items.Add(MakeNotif(1, "Discord", "com.squirrel.Discord.Discord", 2, "Ping 1", "Body 1"));
        notifications.Items.Add(MakeNotif(2, "Discord", "Discord", 4, "Ping 2", "Body 2"));
        notifications.Items.Add(MakeNotif(3, "Slack", "Slack!App", 5, "Thread", "Reply"));
        notifications.Items.Add(MakeNotif(4, "Mail", "Mail!App", 6, "Invoice", "Attached"));
        notifications.Items.Add(MakeNotif(5, "Teams", "Teams!App", 7, "Standup", "Starting"));
        notifications.Items.Add(MakeNotif(6, "Teams", "Teams!App", 8, "Update", "Notes"));
        var (vm, _, _) = CreateSut();

        // 1. DismissPeekItemCommand on Discord (2 items -> 1 item stays peeking; 2nd dismiss auto-exits peek)
        var discordTile = vm.Tiles.Single(t => t.CanonicalKey == "discord");
        vm.ClickTileCommand.Execute(discordTile);
        Assert.True(vm.IsPeeking);

        var newestDiscordItem = vm.PeekingTile!.PeekItems[0];
        vm.DismissPeekItemCommand.Execute(newestDiscordItem);

        Assert.Equal([2u], notifications.DismissedIds);
        Assert.True(vm.IsPeeking);
        Assert.Equal(1, vm.PeekingTile!.BadgeCount);
        Assert.Single(vm.PeekingTile!.PeekItems);

        vm.DismissPeekItemCommand.Execute(vm.PeekingTile!.PeekItems[0]);

        Assert.Equal([2u, 1u], notifications.DismissedIds);
        Assert.False(vm.IsPeeking);
        Assert.Null(vm.PeekingTile);
        Assert.Equal(0, vm.Tiles.Single(t => t.CanonicalKey == "discord").BadgeCount);

        // 2. OpenPeekItemCommand on background Slack (Hwnd == 0) calls OpenApp after WindowActivated and dismisses item
        var slackTile = vm.Tiles.Single(t => t.CanonicalKey == "slack");
        vm.ClickTileCommand.Execute(slackTile);
        var activatedBeforeOpenApp = false;
        vm.WindowActivated += (_, _) =>
        {
            if (notifications.OpenedAumids.Count == 0)
            {
                activatedBeforeOpenApp = true;
            }
        };

        vm.OpenPeekItemCommand.Execute(vm.PeekingTile!.PeekItems[0]);

        Assert.True(activatedBeforeOpenApp);
        Assert.Equal(["Slack!App"], notifications.OpenedAumids);
        Assert.Contains(3u, notifications.DismissedIds);
        Assert.False(vm.IsPeeking);

        // 3. OpenPeekingAppCommand on Mail opens app, dismisses all Mail notifications, exits peek
        var mailTile = vm.Tiles.Single(t => t.CanonicalKey == "mail");
        vm.ClickTileCommand.Execute(mailTile);
        vm.OpenPeekingAppCommand.Execute(null);

        Assert.Equal(["Slack!App", "Mail!App"], notifications.OpenedAumids);
        Assert.Contains(4u, notifications.DismissedIds);
        Assert.False(vm.IsPeeking);

        // 4. ClearPeekingTileCommand on Teams (even when Dismiss fires Changed synchronously!) dismisses all and exits peek
        notifications.RemoveAndRaiseChangedOnDismiss = true;
        var teamsTile = vm.Tiles.Single(t => t.CanonicalKey == "teams");
        vm.ClickTileCommand.Execute(teamsTile);
        vm.ClearPeekingTileCommand.Execute(null);

        Assert.Contains(5u, notifications.DismissedIds);
        Assert.Contains(6u, notifications.DismissedIds);
        Assert.False(vm.IsPeeking);
        Assert.DoesNotContain(vm.Tiles, t => t.CanonicalKey == "teams");
    }

    [Fact]
    public void Claude_working_to_done_increments_badge_while_initial_ready_does_not()
    {
        recentApps.DefaultClaudeHostHwnd = new IntPtr(0x99);
        var (vm, _, _) = CreateSut();

        // SessionStart ("Ready") -> 0 badge, no virtual tile
        claudeSource.Emit(MakeClaudeEvent("s1", "SessionStart", @"D:\work\isla"));
        Assert.Empty(vm.Tiles);
        Assert.False(vm.HasTiles);
        Assert.True(vm.ShowEmptyState);

        // UserPromptSubmit -> virtual Claude tile appears with green working dot, 0 badge
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s1", "UserPromptSubmit", @"D:\work\isla"));
        var claudeTile = Assert.Single(vm.Tiles);
        Assert.Equal("claude", claudeTile.CanonicalKey);
        Assert.True(claudeTile.IsClaudeTile);
        Assert.True(claudeTile.IsWorking);
        Assert.True(claudeTile.ShowWorkingDot);
        Assert.Equal(0, claudeTile.BadgeCount);
        Assert.False(claudeTile.HasBadge);

        // Stop -> Done increments red badge to 1 and hides working dot
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s1", "Stop", @"D:\work\isla"));
        claudeTile = Assert.Single(vm.Tiles);
        Assert.False(claudeTile.IsWorking);
        Assert.False(claudeTile.ShowWorkingDot);
        Assert.Equal(1, claudeTile.BadgeCount);
        Assert.Equal("1", claudeTile.BadgeText);
        Assert.True(claudeTile.HasBadge);

        // Second session PermissionRequest -> BadgeCount == 2
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s2", "PermissionRequest", @"D:\work\api", toolName: "Edit"));
        claudeTile = Assert.Single(vm.Tiles);
        Assert.Equal(2, claudeTile.BadgeCount);
        Assert.Equal("2", claudeTile.BadgeText);
        Assert.True(claudeTile.PeekItems[0].IsUrgent);

        // Click tile to peek -> OpenPeekingAppCommand focuses FindBestClaudeHostWindow, clears unread-Done, keeps NeedsYou badged
        var activatedBeforeHost = false;
        vm.WindowActivated += (_, _) => activatedBeforeHost = activator.ActivatedHwnds.Count == 0;
        vm.ClickTileCommand.Execute(claudeTile);
        Assert.True(vm.IsPeeking);

        vm.OpenPeekingAppCommand.Execute(null);

        Assert.True(activatedBeforeHost);
        Assert.NotEmpty(recentApps.HostLookupQueries);
        Assert.Equal([new IntPtr(0x99)], activator.ActivatedHwnds);
        Assert.False(vm.IsPeeking);
        claudeTile = Assert.Single(vm.Tiles);
        Assert.Equal(1, claudeTile.BadgeCount);
        Assert.Equal("s2", Assert.Single(claudeTile.PeekItems).ClaudeSession!.SessionId);
    }

    [Fact]
    public void Claude_merges_with_open_claude_desktop_window()
    {
        recentApps.Items.Add(MakeApp(0x50, "claude", "Claude", 1, "Claude"));
        var (vm, _, _) = CreateSut();

        claudeSource.Emit(MakeClaudeEvent("s1", "PermissionRequest", @"D:\work\isla", toolName: "Bash"));

        var tile = Assert.Single(vm.Tiles);
        Assert.Equal("claude", tile.CanonicalKey);
        Assert.True(tile.IsClaudeTile);
        Assert.Equal(new IntPtr(0x50), tile.Hwnd);
        Assert.Equal(1, tile.BadgeCount);
        Assert.True(tile.HasBadge);
    }

    [Fact]
    public void ResetPeek_returns_to_grid_and_prunes_closed_windows()
    {
        notifications.Items.Add(MakeNotif(1, "Discord", "Discord", 1));
        var (vm, _, _) = CreateSut();

        vm.ClickTileCommand.Execute(Assert.Single(vm.Tiles));
        Assert.True(vm.IsPeeking);

        vm.OnIslandExpandedChanged(false);
        Assert.False(vm.IsPeeking);
        Assert.Null(vm.PeekingTile);

        vm.OnIslandExpandedChanged(true);
        Assert.Equal(1, recentApps.PruneCalls);
    }

    [Fact]
    public void Forwards_collapsed_text_and_clock_identity()
    {
        var (vm, clockVm, _) = CreateSut();

        Assert.Equal(WidgetIds.Clock, vm.Id);
        Assert.Equal("General", vm.Title);
        Assert.Equal(WidgetPriority.Clock, vm.Priority);
        Assert.True(vm.IsActive);
        Assert.Same(clockVm, vm.Clock);
        Assert.Equal(clockVm.CollapsedText, vm.CollapsedText);

        var changedProps = new List<string?>();
        vm.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        clock.Now = clock.Now.AddMinutes(1);
        clockVm.Refresh();

        Assert.Contains(nameof(GeneralSpaceViewModel.CollapsedText), changedProps);
        Assert.Equal("1:06 PM", vm.CollapsedText);
    }

    [Fact]
    public void PeekingTile_refreshes_on_live_updates_and_closes_when_cleared_externally()
    {
        notifications.Items.Add(MakeNotif(1, "Discord", "Discord", 1, "Ping 1", "A"));
        var (vm, _, _) = CreateSut();

        vm.ClickTileCommand.Execute(Assert.Single(vm.Tiles));
        Assert.Equal(1, vm.PeekingTile!.BadgeCount);

        notifications.RaiseAdded(MakeNotif(2, "Discord", "com.squirrel.Discord.Discord", 2, "Ping 2", "B"));
        Assert.True(vm.IsPeeking);
        Assert.Equal(2, vm.PeekingTile!.BadgeCount);
        Assert.Equal(2, vm.PeekingTile!.PeekItems.Count);

        notifications.Items.Clear();
        notifications.RaiseChanged();
        Assert.False(vm.IsPeeking);
        Assert.Null(vm.PeekingTile);
        Assert.Empty(vm.Tiles);
    }

    [Fact]
    public void Preexisting_working_claude_session_tracks_transition_to_done_and_badge_caps_at_nine_plus()
    {
        var clockVm = new ClockBatteryWidgetViewModel(clock, battery, []);
        var claudeVm = new ClaudeCodeWidgetViewModel(claudeSource, clock, new FakeSound(), () => false);
        claudeSource.Emit(MakeClaudeEvent("pre-1", "UserPromptSubmit", @"D:\work\isla"));

        for (uint i = 1; i <= 10; i++)
        {
            notifications.Items.Add(MakeNotif(i, "Slack", "Slack!App", (int)i, $"Msg {i}", $"Body {i}"));
        }

        var vm = new GeneralSpaceViewModel(clockVm, recentApps, notifications, claudeVm, activator, _ => DummyIcon);

        var slackTile = vm.Tiles.First(t => t.CanonicalKey == "slack");
        Assert.Equal(10, slackTile.BadgeCount);
        Assert.Equal("9+", slackTile.BadgeText);

        clock.Now += TimeSpan.FromSeconds(10);
        claudeSource.Emit(MakeClaudeEvent("pre-1", "Stop", @"D:\work\isla"));

        var claudeTile = vm.Tiles.First(t => t.CanonicalKey == "claude");
        Assert.Equal(1, claudeTile.BadgeCount);

        // Dismissing a Claude session via DismissPeekItemCommand removes it from claudeVm.Sessions and exits peek
        vm.ClickTileCommand.Execute(claudeTile);
        vm.DismissPeekItemCommand.Execute(Assert.Single(vm.PeekingTile!.PeekItems));

        Assert.Empty(claudeVm.Sessions);
        Assert.False(vm.IsPeeking);
    }

    [Fact]
    public void BackCommand_exits_peek_without_dismissing_and_clicking_working_claude_tile_focuses_host()
    {
        recentApps.HostWindowResolver = project => project == "api" ? new IntPtr(0x77) : new IntPtr(0x55);
        var (vm, _, _) = CreateSut();

        // Working Claude tile (unbadged) -> ClickTileCommand raises WindowActivated and calls FindBestClaudeHostWindow(null)
        claudeSource.Emit(MakeClaudeEvent("s1", "UserPromptSubmit", @"D:\work\api"));
        var workingTile = Assert.Single(vm.Tiles);
        Assert.True(workingTile.ShowWorkingDot);

        var activatedBefore = false;
        vm.WindowActivated += (_, _) => activatedBefore = activator.ActivatedHwnds.Count == 0;
        vm.ClickTileCommand.Execute(workingTile);

        Assert.True(activatedBefore);
        Assert.Equal([null], recentApps.HostLookupQueries);
        Assert.Equal([new IntPtr(0x55)], activator.ActivatedHwnds);

        // Move s1 -> Done (unread-finished), s2 -> NeedsYou ("api")
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s1", "Stop", @"D:\work\isla"));
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s2", "PermissionRequest", @"D:\work\api", toolName: "Edit"));

        var claudeTile = Assert.Single(vm.Tiles);
        vm.ClickTileCommand.Execute(claudeTile);
        Assert.True(vm.IsPeeking);

        // BackCommand closes peek without dismissing or clearing anything
        vm.BackCommand.Execute(null);
        Assert.False(vm.IsPeeking);
        Assert.Equal(2, Assert.Single(vm.Tiles).BadgeCount);

        // OpenPeekItemCommand on NeedsYou ("api") focuses FindBestClaudeHostWindow("api")
        vm.ClickTileCommand.Execute(Assert.Single(vm.Tiles));
        var urgentItem = vm.PeekingTile!.PeekItems.First(p => p.IsUrgent);
        vm.OpenPeekItemCommand.Execute(urgentItem);

        Assert.Equal("api", recentApps.HostLookupQueries.Last());
        Assert.Equal(new IntPtr(0x77), activator.ActivatedHwnds.Last());
        Assert.False(vm.IsPeeking);

        // ClearPeekingTileCommand clears unread-Done while keeping NeedsYou badged
        vm.ClickTileCommand.Execute(Assert.Single(vm.Tiles));
        vm.ClearPeekingTileCommand.Execute(null);
        Assert.False(vm.IsPeeking);
        var afterClear = Assert.Single(vm.Tiles);
        Assert.Equal(1, afterClear.BadgeCount);
        Assert.Equal("s2", Assert.Single(afterClear.PeekItems).ClaudeSession!.SessionId);
    }

    [Fact]
    public void WidgetTemplates_registers_general_collapsed_and_expanded_templates()
    {
        var templatesPath = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(CallerPath())!, "..", "..", "src", "Isla", "Island", "WidgetTemplates.xaml"));
        var doc = XDocument.Load(templatesPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var keys = doc.Descendants()
            .Select(e => e.Attribute(x + "Key")?.Value)
            .Where(k => k is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains($"{nameof(GeneralSpaceViewModel)}.Collapsed", keys);
        Assert.Contains($"{nameof(GeneralSpaceViewModel)}.Expanded", keys);
    }

    [Fact]
    public void General_view_references_only_defined_resources_and_theme_brushes()
    {
        var sharedPath = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(CallerPath())!, "..", "..", "src", "Isla", "Island", "SharedStyles.xaml"));
        var sharedDoc = XDocument.Load(sharedPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var sharedKeys = sharedDoc.Descendants()
            .Select(e => e.Attribute(x + "Key")?.Value)
            .Where(k => k is not null)
            .ToHashSet(StringComparer.Ordinal);

        var viewPath = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(CallerPath())!, "..", "..", "src", "Isla", "Widgets", "General", "GeneralSpaceExpandedView.xaml"));
        var viewText = File.ReadAllText(viewPath);
        Assert.DoesNotContain("Â", viewText);
        Assert.DoesNotContain("â€", viewText);

        var viewDoc = XDocument.Parse(viewText);
        var localKeys = viewDoc.Descendants()
            .Select(e => e.Attribute(x + "Key")?.Value)
            .Where(k => k is not null)
            .ToHashSet(StringComparer.Ordinal);

        var allAttrValues = viewDoc.Descendants().Attributes().Select(a => a.Value).ToList();
        foreach (var val in allAttrValues)
        {
            if (val.Contains("StaticResource ", StringComparison.Ordinal))
            {
                var key = val.Split("StaticResource ")[1].TrimEnd('}', ' ').Split(',')[0].Trim();
                Assert.True(sharedKeys.Contains(key) || localKeys.Contains(key),
                    $"GeneralSpaceExpandedView.xaml references missing StaticResource '{key}'");
            }

            if (val.Contains("DynamicResource ", StringComparison.Ordinal))
            {
                var key = val.Split("DynamicResource ")[1].TrimEnd('}', ' ').Split(',')[0].Trim();
                Assert.True(sharedKeys.Contains(key),
                    $"GeneralSpaceExpandedView.xaml references missing DynamicResource '{key}'");
            }

            Assert.DoesNotContain("White", val, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string CallerPath([CallerFilePath] string path = "") => path;
}
