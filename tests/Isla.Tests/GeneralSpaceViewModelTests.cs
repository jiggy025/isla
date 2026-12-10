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
using Isla.Widgets.Launcher;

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
        public event EventHandler<PendingPermission>? PermissionRequested;
        public void Emit(ClaudeHookEvent evt) => EventReceived?.Invoke(this, evt);
        public void Request(PendingPermission pending) => PermissionRequested?.Invoke(this, pending);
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

    private sealed class FakeNotificationCatalog : INotificationAppCatalog
    {
        public List<NotificationAppCandidate> Candidates { get; } = [];
        public int LoadCalls { get; private set; }

        public IReadOnlyList<NotificationAppCandidate> LoadCandidates()
        {
            LoadCalls++;
            return [.. Candidates];
        }
    }

    private sealed class FakeAiHookController : IAiHookController
    {
        public HashSet<string> Supported { get; } = new(["claude", "antigravity"], StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Connected { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> ConnectCalls { get; } = [];
        public List<string> DisconnectCalls { get; } = [];

        public bool SupportsHooks(string canonicalKey) => Supported.Contains(canonicalKey);
        public bool IsConnected(string canonicalKey) => Connected.Contains(canonicalKey);

        public bool Connect(string canonicalKey, out string? error)
        {
            error = null;
            ConnectCalls.Add(canonicalKey);
            Connected.Add(canonicalKey);
            return true;
        }

        public bool Disconnect(string canonicalKey, out string? error)
        {
            error = null;
            DisconnectCalls.Add(canonicalKey);
            Connected.Remove(canonicalKey);
            return true;
        }

        public bool EnsurePermissionTimeout(out string? error)
        {
            error = null;
            return true;
        }
    }

    private sealed class FakeProcessLauncher : IProcessLauncher
    {
        public List<(string Target, string? Arguments)> Started { get; } = [];

        public void Start(string target, string? arguments) => Started.Add((target, arguments));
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
    private readonly FakeNotificationCatalog catalog = new();
    private readonly FakeAiHookController hookController = new();
    private readonly FakeProcessLauncher launcher = new();

    public GeneralSpaceViewModelTests() => CultureInfo.CurrentCulture = new CultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = originalCulture;

    private static WatchedAppSetting Watch(
        string key,
        string displayName,
        string? aumid = null,
        string? exePath = null) =>
        new()
        {
            Key = key,
            DisplayName = displayName,
            AppUserModelId = aumid,
            ExecutablePath = exePath,
        };

    private (GeneralSpaceViewModel Vm, ClockBatteryWidgetViewModel Clock, ClaudeCodeWidgetViewModel Claude) CreateSut(
        params WatchedAppSetting[] watchedApps)
    {
        var clockVm = new ClockBatteryWidgetViewModel(clock, battery, []);
        var claudeVm = new ClaudeCodeWidgetViewModel(claudeSource, clock, new FakeSound(), () => false);
        var vm = new GeneralSpaceViewModel(
            clockVm,
            recentApps,
            notifications,
            claudeVm,
            activator,
            _ => DummyIcon,
            watchedApps,
            catalog,
            hookController,
            launcher);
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
        string? message = null,
        string agent = "claude") =>
        new(sessionId, cwd, eventName, notificationType, toolName, message, clock.Now, agent);

    [Fact]
    public void Shows_only_cherry_picked_apps_and_appends_add_tile_when_under_six()
    {
        // Unpicked open apps and unpicked notifications must NOT appear.
        recentApps.Items.Add(MakeApp(0x11, "Code", "VS Code", 1));
        notifications.Items.Add(MakeNotif(1, "Slack", "Slack!App", 2, "Ping", "Unpicked"));

        var (emptyVm, _, _) = CreateSut();
        var onlyAdd = Assert.Single(emptyVm.Tiles);
        Assert.True(onlyAdd.IsAddTile);

        // Two cherry-picked apps -> 2 watched tiles + trailing "+" Add tile.
        var (twoVm, _, _) = CreateSut(
            Watch("edge", "Edge", "MSEdge"),
            Watch("antigravity", "Antigravity", "electron.app.Antigravity"));

        Assert.Equal(3, twoVm.Tiles.Count);
        Assert.Equal(["edge", "antigravity"], twoVm.Tiles.Take(2).Select(t => t.CanonicalKey));
        Assert.True(twoVm.Tiles[2].IsAddTile);
        Assert.DoesNotContain(twoVm.Tiles, t => t.CanonicalKey is "vscode" or "slack");

        // Six cherry-picked apps -> hides "+" Add tile.
        var (fullVm, _, _) = CreateSut(
            Watch("edge", "Edge"),
            Watch("claude", "Claude"),
            Watch("antigravity", "Antigravity"),
            Watch("codex", "Codex"),
            Watch("discord", "Discord"),
            Watch("spotify", "Spotify"));

        Assert.Equal(6, fullVm.Tiles.Count);
        Assert.DoesNotContain(fullVm.Tiles, t => t.IsAddTile);
    }

    [Fact]
    public void OpenPicker_loads_catalog_excluding_already_watched_apps_and_adding_persists()
    {
        catalog.Candidates.Add(new NotificationAppCandidate(
            "antigravity", "Antigravity", "electron.app.Antigravity", null, DummyIcon, true, NotificationSourceKind.AiHooks));
        catalog.Candidates.Add(new NotificationAppCandidate(
            "edge", "Edge", "MSEdge", @"C:\Edge\msedge.exe", DummyIcon, false, NotificationSourceKind.Notifications));
        catalog.Candidates.Add(new NotificationAppCandidate(
            "codex", "Codex", "OpenAI.Codex_2p2nqsd0c76g0!App", null, DummyIcon, false, NotificationSourceKind.Notifications));

        var (vm, _, _) = CreateSut(Watch("edge", "Edge", "MSEdge"));
        var savedCount = 0;
        vm.WatchedAppsChanged += (_, _) => savedCount++;

        // Clicking the "+" tile opens the inline picker.
        var addTile = vm.Tiles.Last();
        Assert.True(addTile.IsAddTile);
        vm.ClickTileCommand.Execute(addTile);

        Assert.True(vm.IsPickingApp);
        Assert.False(vm.IsGridVisible);
        Assert.Equal(1, catalog.LoadCalls);
        Assert.Equal(["antigravity", "codex"], vm.AvailableApps.Select(a => a.CanonicalKey));

        // Picking Antigravity closes picker, adds tile, and raises WatchedAppsChanged.
        vm.AddWatchedAppCommand.Execute(vm.AvailableApps[0]);

        Assert.False(vm.IsPickingApp);
        Assert.True(vm.IsGridVisible);
        Assert.Equal(1, savedCount);
        Assert.Equal(["edge", "antigravity"], vm.WatchedApps.Select(w => w.Key));
        Assert.Contains(vm.Tiles, t => t.CanonicalKey == "antigravity");
    }

    [Fact]
    public void RemoveWatchedApp_removes_tile_and_raises_WatchedAppsChanged()
    {
        var (vm, _, _) = CreateSut(
            Watch("edge", "Edge"),
            Watch("antigravity", "Antigravity"));

        var savedCount = 0;
        vm.WatchedAppsChanged += (_, _) => savedCount++;

        var edgeTile = vm.Tiles.Single(t => t.CanonicalKey == "edge");
        vm.RemoveWatchedAppCommand.Execute(edgeTile);

        Assert.Equal(1, savedCount);
        Assert.Equal(["antigravity"], vm.WatchedApps.Select(w => w.Key));
        Assert.DoesNotContain(vm.Tiles, t => t.CanonicalKey == "edge");
        Assert.True(vm.Tiles.Last().IsAddTile);
    }

    [Fact]
    public void Routes_each_ai_agent_to_its_matching_watched_tile_and_ignores_unpicked_apps()
    {
        var (vm, _, _) = CreateSut(
            Watch("claude", "Claude"),
            Watch("antigravity", "Antigravity"));

        // Antigravity Working -> Done badges ONLY Antigravity (not Claude).
        claudeSource.Emit(MakeClaudeEvent("ag-1", "UserPromptSubmit", @"D:\work\isla", agent: "antigravity"));
        var agWorking = vm.Tiles.Single(t => t.CanonicalKey == "antigravity");
        var claudeIdle = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.True(agWorking.ShowWorkingDot);
        Assert.False(claudeIdle.ShowWorkingDot);
        Assert.Equal(0, claudeIdle.BadgeCount);

        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("ag-1", "Stop", @"D:\work\isla", agent: "antigravity"));
        Assert.Equal(1, vm.Tiles.Single(t => t.CanonicalKey == "antigravity").BadgeCount);
        Assert.Equal(0, vm.Tiles.Single(t => t.CanonicalKey == "claude").BadgeCount);

        // Claude NeedsYou badges ONLY Claude.
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("cl-1", "PermissionRequest", @"D:\work\api", toolName: "Bash", agent: "claude"));
        Assert.Equal(1, vm.Tiles.Single(t => t.CanonicalKey == "claude").BadgeCount);
        Assert.Equal(1, vm.Tiles.Single(t => t.CanonicalKey == "antigravity").BadgeCount);

        // An unpicked Codex session gets a temporary tile, never a saved one.
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("cx-1", "PermissionRequest", @"D:\work\api", agent: "codex"));
        Assert.True(vm.Tiles.Single(t => t.CanonicalKey == "codex").IsTemporary);
        Assert.DoesNotContain(vm.WatchedApps, w => w.Key == "codex");
    }

    private PendingPermission MakeRequest(
        string requestId, string sessionId, string tool, string summary, bool complete = true, string cwd = @"D:\work\isla",
        string? description = null) =>
        new(
            new ClaudeHookEvent(
                sessionId, cwd, "PermissionRequest", null, tool, null, clock.Now, "claude", requestId, summary, complete, description),
            new MemoryStream(),
            null);

    [Fact]
    public void Pending_permission_gets_its_own_row_with_summary_and_buttons()
    {
        var (vm, _, _) = CreateSut(Watch("claude", "Claude"));
        const string command = "dotnet build src/Isla -c Release && echo a-very-long-command-that-must-never-be-cut";

        claudeSource.Request(MakeRequest("r1", "s1", "Bash", command));

        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(2, tile.PeekItems.Count);

        var row = tile.PeekItems[0];
        Assert.NotNull(row.Request);
        Assert.Equal("Bash: " + command, row.Title);
        Assert.Equal(@"D:\work\isla", row.Body);
        Assert.True(row.Request!.CanApprove);
        Assert.True(row.IsUrgent);
        Assert.False(row.CanDismiss);

        // The session's own row follows the request row.
        Assert.Null(tile.PeekItems[1].Request);
        Assert.Equal("s1", tile.PeekItems[1].ClaudeSession!.SessionId);

        // A request row is not an extra alert: the badge still counts one session.
        Assert.Equal(1, tile.BadgeCount);

        // Answering removes the row from the list.
        row.Request.DenyCommand.Execute(null);
        tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.DoesNotContain(tile.PeekItems, p => p.Request is not null);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("deny")]
    [InlineData("closed")]
    public void Completing_single_and_multiple_requests_updates_session_status_and_tile_badge(string outcome)
    {
        var (vm, _, claude) = CreateSut(Watch("claude", "Claude"));
        var r1 = MakeRequest("r1", "s1", "Bash", "one");
        var r2 = MakeRequest("r2", "s1", "Edit", "two");
        claudeSource.Request(r1);
        claudeSource.Request(r2);

        var session = Assert.Single(claude.Sessions);
        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(1, tile.BadgeCount);

        // Answering 1st of 2 keeps NeedsYou and BadgeCount == 1.
        tile.PeekItems[0].Request!.ApproveCommand.Execute(null);
        tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(ClaudeSessionStatus.NeedsYou, session.Status);
        Assert.Equal(1, tile.BadgeCount);
        Assert.True(tile.HasBadge);
        Assert.Single(tile.PeekItems, p => p.Request is not null);

        // Completing 2nd transitions to Working and drops BadgeCount to 0.
        clock.Now += TimeSpan.FromSeconds(5);
        switch (outcome)
        {
            case "approve":
                tile.PeekItems.Single(p => p.Request is not null).Request!.ApproveCommand.Execute(null);
                break;
            case "deny":
                tile.PeekItems.Single(p => p.Request is not null).Request!.DenyCommand.Execute(null);
                break;
            case "closed":
                r2.RaiseClosed();
                break;
        }

        tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("Working", session.Detail);
        Assert.Equal(0, tile.BadgeCount);
        Assert.False(tile.HasBadge);
        Assert.True(tile.ShowWorkingDot);
        Assert.DoesNotContain(tile.PeekItems, p => p.Request is not null);
    }

    [Fact]
    public void Request_row_titles_with_the_description_and_shows_the_full_command_underneath()
    {
        var (vm, _, _) = CreateSut(Watch("claude", "Claude"));
        claudeSource.Request(MakeRequest("r1", "s1", "PowerShell", "New-Item -Path D:\\x", description: "Create an empty test folder"));
        claudeSource.Request(MakeRequest("r2", "s2", "Edit", @"D:\a\b.cs"));

        var rows = vm.Tiles.Single(t => t.CanonicalKey == "claude").PeekItems.Where(p => p.IsPermissionRequest).ToList();
        var described = rows.Single(r => r.ClaudeSession!.SessionId == "s1");
        Assert.Equal("Create an empty test folder", described.Title);
        Assert.Equal("New-Item -Path D:\\x", described.Body);

        var plain = rows.Single(r => r.ClaudeSession!.SessionId == "s2");
        Assert.Equal(@"Edit: D:\a\b.cs", plain.Title);
        Assert.Equal(@"D:\work\isla", plain.Body);
    }

    [Fact]
    public void Disabling_approval_keeps_tile_badge_and_NeedsYou_session_row()
    {
        var (vm, _, claude) = CreateSut(Watch("claude", "Claude"));
        claudeSource.Request(MakeRequest("r1", "s1", "Bash", "dotnet test"));

        claude.IsApproveEnabled = false;

        var session = Assert.Single(claude.Sessions);
        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(ClaudeSessionStatus.NeedsYou, session.Status);
        Assert.Equal(1, tile.BadgeCount);
        Assert.DoesNotContain(tile.PeekItems, p => p.Request is not null);
        var row = Assert.Single(tile.PeekItems);
        Assert.True(row.IsUrgent);
    }

    [Fact]
    public void Parallel_PostToolUse_keeps_request_rows_adjacent_to_own_session_when_another_NeedsYou_session_exists()
    {
        var (vm, _, _) = CreateSut(Watch("claude", "Claude"));

        // Older NeedsYou session s2 (plain notification/permission without buttons) + s1 with a pending request.
        claudeSource.Emit(MakeClaudeEvent("s2", "Elicitation", @"D:\work\other", message: "Pick one"));
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Request(MakeRequest("r1", "s1", "Bash", "dotnet build"));

        // Parallel PostToolUse arrives for s1 while r1 is still unanswered.
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s1", "PostToolUse", toolName: "Read"));

        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(3, tile.PeekItems.Count);
        Assert.True(tile.PeekItems[0].IsPermissionRequest);
        Assert.Equal("s1", tile.PeekItems[0].ClaudeSession!.SessionId);
        Assert.False(tile.PeekItems[1].IsPermissionRequest);
        Assert.Equal("s1", tile.PeekItems[1].ClaudeSession!.SessionId);
        Assert.True(tile.PeekItems[1].IsUrgent);
        Assert.False(tile.PeekItems[1].IsWorking);
        Assert.EndsWith("· Needs you", tile.PeekItems[1].Title);
        Assert.Equal("s2", tile.PeekItems[2].ClaudeSession!.SessionId);
        Assert.Equal(2, tile.BadgeCount);

        // Even when s2 becomes newer than s1, s1's request row stays adjacent above s1's session row.
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s2", "Elicitation", @"D:\work\other", message: "Pick again"));
        tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(3, tile.PeekItems.Count);
        Assert.Equal("s2", tile.PeekItems[0].ClaudeSession!.SessionId);
        Assert.True(tile.PeekItems[1].IsPermissionRequest);
        Assert.Equal("s1", tile.PeekItems[1].ClaudeSession!.SessionId);
        Assert.False(tile.PeekItems[2].IsPermissionRequest);
        Assert.Equal("s1", tile.PeekItems[2].ClaudeSession!.SessionId);
    }

    [Fact]
    public void Blank_ToolName_on_permission_request_does_not_render_leading_colon()
    {
        var (vm, _, _) = CreateSut(Watch("claude", "Claude"));
        claudeSource.Request(MakeRequest("r1", "s1", "", "dotnet test --no-build"));

        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        var row = tile.PeekItems[0];
        Assert.Equal("dotnet test --no-build", row.Title);
    }

    [Fact]
    public void Row_without_CanApprove_has_no_approve()
    {
        var (vm, _, _) = CreateSut(Watch("claude", "Claude"));

        claudeSource.Request(MakeRequest("r1", "s1", "Bash", "a long cut command", complete: false));

        var row = vm.Tiles.Single(t => t.CanonicalKey == "claude").PeekItems[0];
        Assert.NotNull(row.Request);
        Assert.False(row.Request!.CanApprove);
        Assert.False(row.Request.ApproveCommand.CanExecute(null));
        Assert.True(row.Request.DenyCommand.CanExecute(null));
    }

    [Fact]
    public void Request_row_stays_listed_when_a_parallel_tool_flips_status_to_working()
    {
        var (vm, _, _) = CreateSut(Watch("edge", "Edge"), Watch("claude", "Claude"));
        notifications.Items.Add(MakeNotif(1, "Edge", "Edge", -1));
        notifications.RaiseChanged();

        claudeSource.Request(MakeRequest("r1", "s1", "Bash", "rm -rf build"));
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s1", "PostToolUse", toolName: "Read"));

        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Contains(tile.PeekItems, p => p.Request is not null);
        Assert.Equal(1, tile.BadgeCount);
        Assert.True(tile.HasBadge);
        Assert.False(tile.ShowWorkingDot);
        Assert.Equal(clock.Now, tile.SortTimestamp);
        Assert.Equal("claude", vm.Tiles[0].CanonicalKey);
    }

    [Fact]
    public void Several_requests_each_get_a_row_before_their_session_row()
    {
        var (vm, _, claude) = CreateSut(Watch("claude", "Claude"));
        claudeSource.Request(MakeRequest("r1", "s1", "Bash", "one"));
        claudeSource.Request(MakeRequest("r2", "s1", "Edit", "two"));

        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(["Bash: one", "Edit: two"], tile.PeekItems.Where(p => p.Request is not null).Select(p => p.Title));
        Assert.Null(tile.PeekItems[^1].Request);
        Assert.Same(claude.Sessions[0].PendingPermissions[1], claude.LatestPermission);
    }

    [Fact]
    public void Working_sessions_are_listed_after_needs_you()
    {
        var (vm, _, _) = CreateSut(Watch("claude", "Claude"));

        claudeSource.Emit(MakeClaudeEvent("s-done", "UserPromptSubmit"));
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s-done", "Stop"));
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s-work", "UserPromptSubmit"));
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s-need", "PermissionRequest", toolName: "Bash"));

        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.Equal(["s-need", "s-work", "s-done"], tile.PeekItems.Select(p => p.ClaudeSession!.SessionId));
        Assert.EndsWith("· Working", tile.PeekItems[1].Title);
        Assert.False(tile.PeekItems[1].IsUrgent);
        Assert.Equal(2, tile.BadgeCount); // working sessions are listed but not counted
    }

    [Fact]
    public void Working_only_tile_opens_list_without_badge()
    {
        var (vm, _, _) = CreateSut(Watch("claude", "Claude"));
        claudeSource.Emit(MakeClaudeEvent("s1", "UserPromptSubmit"));

        var tile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.False(tile.HasBadge);
        Assert.True(tile.HasListItems);
        Assert.True(tile.ShowWorkingDot);

        vm.ClickTileCommand.Execute(tile);

        Assert.Equal("claude", vm.PeekingTile?.CanonicalKey);
    }

    [Fact]
    public void Agent_not_in_general_apps_gets_temporary_tile()
    {
        var (vm, _, _) = CreateSut(
            Watch("edge", "Edge"),
            Watch("antigravity", "Antigravity"),
            Watch("codex", "Codex"),
            Watch("discord", "Discord"));

        claudeSource.Emit(MakeClaudeEvent("s1", "UserPromptSubmit", agent: "claude"));

        var temp = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        Assert.True(temp.IsTemporary);
        Assert.False(temp.IsWatchedTile); // no "Remove" menu on a tile you never added
        Assert.Equal("Claude", temp.DisplayName);
        Assert.All(vm.Tiles.Where(t => t.CanonicalKey != "claude"), t => Assert.False(t.IsTemporary));
        Assert.Contains(vm.Tiles, t => t.IsAddTile);
        Assert.Equal(6, vm.Tiles.Count);
        Assert.DoesNotContain(vm.WatchedApps, w => w.Key == "claude");
    }

    [Fact]
    public void Temporary_tile_never_pushes_the_grid_past_six()
    {
        // 5 watched + 1 temporary: the temporary tile takes the Add tile's slot.
        var (five, _, _) = CreateSut(
            Watch("edge", "Edge"), Watch("antigravity", "Antigravity"), Watch("codex", "Codex"),
            Watch("discord", "Discord"), Watch("spotify", "Spotify"));
        claudeSource.Emit(MakeClaudeEvent("s1", "UserPromptSubmit", agent: "claude"));
        Assert.Equal(6, five.Tiles.Count);
        Assert.Contains(five.Tiles, t => t.IsTemporary);
        Assert.DoesNotContain(five.Tiles, t => t.IsAddTile);

        // 6 watched: no room, so no temporary tile (the island pill still alerts).
        var (six, _, _) = CreateSut(
            Watch("edge", "Edge"), Watch("antigravity", "Antigravity"), Watch("codex", "Codex"),
            Watch("discord", "Discord"), Watch("spotify", "Spotify"), Watch("slack", "Slack"));
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s2", "UserPromptSubmit", agent: "claude"));
        Assert.Equal(6, six.Tiles.Count);
        Assert.DoesNotContain(six.Tiles, t => t.IsTemporary);
        Assert.False(six.OpenAgentList("claude"));
    }

    [Fact]
    public void Removed_agent_does_not_come_back_as_temporary_tile_until_its_sessions_end()
    {
        var (vm, _, claude) = CreateSut(Watch("claude", "Claude"));
        claudeSource.Emit(MakeClaudeEvent("s1", "UserPromptSubmit"));

        vm.RemoveWatchedAppCommand.Execute(vm.Tiles.Single(t => t.CanonicalKey == "claude"));

        Assert.DoesNotContain(vm.Tiles, t => t.CanonicalKey == "claude");

        // Once that agent has nothing listed, a later session may show a temporary tile again.
        claude.DismissCommand.Execute(claude.Sessions.Single());
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s2", "UserPromptSubmit"));

        Assert.True(vm.Tiles.Single(t => t.CanonicalKey == "claude").IsTemporary);
    }

    [Fact]
    public void Temporary_tile_disappears_when_sessions_are_cleared()
    {
        var (vm, _, claude) = CreateSut();
        claudeSource.Emit(MakeClaudeEvent("cx-1", "PermissionRequest", agent: "codex"));
        Assert.Contains(vm.Tiles, t => t.CanonicalKey == "codex" && t.IsTemporary);

        claude.DismissCommand.Execute(claude.Sessions.Single());

        Assert.DoesNotContain(vm.Tiles, t => t.CanonicalKey == "codex");
        Assert.True(Assert.Single(vm.Tiles).IsAddTile);
    }

    [Fact]
    public void OpenAgentList_opens_that_agents_list()
    {
        var (vm, _, _) = CreateSut(Watch("antigravity", "Antigravity"), Watch("edge", "Edge"));

        Assert.False(vm.OpenAgentList("antigravity")); // nothing to list yet
        Assert.Null(vm.PeekingTile);

        claudeSource.Emit(MakeClaudeEvent("ag-1", "UserPromptSubmit", agent: "antigravity"));

        Assert.True(vm.OpenAgentList("antigravity"));
        Assert.Equal("antigravity", vm.PeekingTile?.CanonicalKey);
        Assert.False(vm.OpenAgentList("cursor"));
    }

    [Fact]
    public void Peeking_tile_stays_open_while_only_working_sessions_remain()
    {
        var (vm, _, _) = CreateSut(Watch("claude", "Claude"));
        claudeSource.Emit(MakeClaudeEvent("s1", "PermissionRequest", toolName: "Bash"));
        vm.ClickTileCommand.Execute(vm.Tiles.Single(t => t.CanonicalKey == "claude"));
        Assert.NotNull(vm.PeekingTile);

        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("s1", "PostToolUse", toolName: "Bash"));

        Assert.NotNull(vm.PeekingTile);
        Assert.False(vm.PeekingTile!.HasBadge);
        Assert.True(vm.PeekingTile.HasListItems);
    }

    [Fact]
    public void Clicking_closed_unbadged_watched_tile_launches_exe_or_aumid()
    {
        var (vm, _, _) = CreateSut(
            Watch("edge", "Edge", aumid: "MSEdge", exePath: @"C:\Edge\msedge.exe"),
            Watch("codex", "Codex", aumid: "OpenAI.Codex_2p2nqsd0c76g0!App"));

        var windowActivatedCount = 0;
        vm.WindowActivated += (_, _) => windowActivatedCount++;

        // Edge is closed -> launches ExecutablePath via IProcessLauncher.
        vm.ClickTileCommand.Execute(vm.Tiles.Single(t => t.CanonicalKey == "edge"));
        Assert.Equal(1, windowActivatedCount);
        Assert.Equal([(@"C:\Edge\msedge.exe", (string?)null)], launcher.Started);
        Assert.Empty(notifications.OpenedAumids);

        // Codex has only AUMID and is closed -> opens via notifications.OpenApp (shell:AppsFolder).
        vm.ClickTileCommand.Execute(vm.Tiles.Single(t => t.CanonicalKey == "codex"));
        Assert.Equal(2, windowActivatedCount);
        Assert.Equal(["OpenAI.Codex_2p2nqsd0c76g0!App"], notifications.OpenedAumids);
    }

    [Fact]
    public void ToggleLiveHooks_connects_and_disconnects_via_hook_controller()
    {
        var (vm, _, _) = CreateSut(
            Watch("antigravity", "Antigravity"),
            Watch("edge", "Edge"));

        var agTile = vm.Tiles.Single(t => t.CanonicalKey == "antigravity");
        var edgeTile = vm.Tiles.Single(t => t.CanonicalKey == "edge");

        Assert.True(agTile.SupportsLiveHooks);
        Assert.False(agTile.AreHooksConnected);
        Assert.Equal("Connect live AI hooks", agTile.ToggleHooksMenuText);
        Assert.False(edgeTile.SupportsLiveHooks);

        vm.ToggleHooksCommand.Execute(agTile);
        Assert.Equal(["antigravity"], hookController.ConnectCalls);
        agTile = vm.Tiles.Single(t => t.CanonicalKey == "antigravity");
        Assert.True(agTile.AreHooksConnected);
        Assert.Equal("Disconnect live AI hooks", agTile.ToggleHooksMenuText);

        vm.ToggleHooksCommand.Execute(agTile);
        Assert.Equal(["antigravity"], hookController.DisconnectCalls);
        agTile = vm.Tiles.Single(t => t.CanonicalKey == "antigravity");
        Assert.False(agTile.AreHooksConnected);
    }

    [Fact]
    public void Absolute_deduplication_merges_recent_app_and_multiple_notifications_into_one_tile()
    {
        recentApps.Items.Add(MakeApp(0x10, "Discord", "Discord", 1, "General - Discord"));
        notifications.Items.Add(MakeNotif(1, "Discord", "com.squirrel.Discord.Discord", 2, "Alex", "Ping 1"));
        notifications.Items.Add(MakeNotif(2, "Discord", "Discord", 5, "Sam", "Ping 2"));

        var (vm, _, _) = CreateSut(Watch("discord", "Discord", "com.squirrel.Discord.Discord"));

        var tile = vm.Tiles.Single(t => !t.IsAddTile);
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
    public void Badged_watched_tiles_float_to_front_while_unbadged_keep_picked_order()
    {
        notifications.Items.Add(MakeNotif(10, "Discord", "com.squirrel.Discord.Discord", 10, "DM", "Hey"));
        notifications.Items.Add(MakeNotif(11, "Edge", "Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!https://www.facebook.com/", 12, "Facebook", "New message"));

        var (vm, _, _) = CreateSut(
            Watch("claude", "Claude"),
            Watch("antigravity", "Antigravity"),
            Watch("discord", "Discord"),
            Watch("edge", "Edge"));

        Assert.Equal(
            ["edge", "discord", "claude", "antigravity"],
            vm.Tiles.Where(t => !t.IsAddTile).Select(t => t.CanonicalKey));
    }

    [Fact]
    public void Clicking_unbadged_open_tile_activates_window_and_raises_WindowActivated()
    {
        recentApps.Items.Add(MakeApp(0x42, "Code", "VS Code", 1, "Isla - Visual Studio Code"));
        var (vm, _, _) = CreateSut(Watch("vscode", "VS Code"));

        var events = new List<string>();
        vm.WindowActivated += (_, _) =>
        {
            events.Add("WindowActivated");
            Assert.Empty(activator.ActivatedHwnds);
        };

        var tile = vm.Tiles.Single(t => !t.IsAddTile);
        vm.ClickTileCommand.Execute(tile);

        Assert.Equal(["WindowActivated"], events);
        Assert.Equal([new IntPtr(0x42)], activator.ActivatedHwnds);
        Assert.False(vm.IsPeeking);
        Assert.Null(vm.PeekingTile);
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

        var (vm, _, _) = CreateSut(
            Watch("discord", "Discord"),
            Watch("slack", "Slack", "Slack!App"),
            Watch("mail", "Mail", "Mail!App"),
            Watch("teams", "Teams", "Teams!App"));

        var discordTile = vm.Tiles.Single(t => t.CanonicalKey == "discord");
        vm.ClickTileCommand.Execute(discordTile);
        Assert.True(vm.IsPeeking);

        vm.DismissPeekItemCommand.Execute(vm.PeekingTile!.PeekItems[0]);
        Assert.Equal([2u], notifications.DismissedIds);
        Assert.True(vm.IsPeeking);
        Assert.Equal(1, vm.PeekingTile!.BadgeCount);

        vm.DismissPeekItemCommand.Execute(vm.PeekingTile!.PeekItems[0]);
        Assert.Equal([2u, 1u], notifications.DismissedIds);
        Assert.False(vm.IsPeeking);

        var slackTile = vm.Tiles.Single(t => t.CanonicalKey == "slack");
        vm.ClickTileCommand.Execute(slackTile);
        vm.OpenPeekItemCommand.Execute(vm.PeekingTile!.PeekItems[0]);
        Assert.Equal(["Slack!App"], notifications.OpenedAumids);
        Assert.Contains(3u, notifications.DismissedIds);
        Assert.False(vm.IsPeeking);

        var mailTile = vm.Tiles.Single(t => t.CanonicalKey == "mail");
        vm.ClickTileCommand.Execute(mailTile);
        vm.OpenPeekingAppCommand.Execute(null);
        Assert.Equal(["Slack!App", "Mail!App"], notifications.OpenedAumids);
        Assert.Contains(4u, notifications.DismissedIds);
        Assert.False(vm.IsPeeking);

        notifications.RemoveAndRaiseChangedOnDismiss = true;
        var teamsTile = vm.Tiles.Single(t => t.CanonicalKey == "teams");
        vm.ClickTileCommand.Execute(teamsTile);
        vm.ClearPeekingTileCommand.Execute(null);
        Assert.Contains(5u, notifications.DismissedIds);
        Assert.Contains(6u, notifications.DismissedIds);
        Assert.False(vm.IsPeeking);
        Assert.Equal(0, vm.Tiles.Single(t => t.CanonicalKey == "teams").BadgeCount);
    }

    [Fact]
    public void ResetPeek_and_picker_on_collapse_and_prunes_closed_windows_on_expand()
    {
        notifications.Items.Add(MakeNotif(1, "Discord", "Discord", 1));
        var (vm, _, _) = CreateSut(Watch("discord", "Discord"));

        vm.ClickTileCommand.Execute(vm.Tiles.Single(t => t.CanonicalKey == "discord"));
        Assert.True(vm.IsPeeking);

        vm.OnIslandExpandedChanged(false);
        Assert.False(vm.IsPeeking);
        Assert.Null(vm.PeekingTile);

        vm.OpenPickerCommand.Execute(null);
        Assert.True(vm.IsPickingApp);

        vm.OnIslandExpandedChanged(false);
        Assert.False(vm.IsPickingApp);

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
    public void AddCustomExecutable_adds_app_and_caps_badge_at_nine_plus()
    {
        var (vm, _, _) = CreateSut();
        vm.OpenPickerCommand.Execute(null);

        vm.AddCustomExecutable(@"C:\Tools\Slack.exe");

        Assert.False(vm.IsPickingApp);
        Assert.Single(vm.WatchedApps, w => w.Key == "slack" && w.ExecutablePath == @"C:\Tools\Slack.exe");

        for (uint i = 1; i <= 10; i++)
        {
            notifications.Items.Add(MakeNotif(i, "Slack", "Slack!App", (int)i, $"Msg {i}", $"Body {i}"));
        }
        notifications.RaiseChanged();

        var slackTile = vm.Tiles.Single(t => t.CanonicalKey == "slack");
        Assert.Equal(10, slackTile.BadgeCount);
        Assert.Equal("9+", slackTile.BadgeText);
    }

    [Fact]
    public void Standalone_notify_done_and_repeated_stop_badge_tile_while_session_start_stays_unbadged()
    {
        var (vm, _, _) = CreateSut(Watch("codex", "Codex"));

        // SessionStart ("Ready") must NOT badge the watched tile.
        claudeSource.Emit(MakeClaudeEvent("s1", "SessionStart", @"D:\work\isla", agent: "codex"));
        Assert.Equal(0, vm.Tiles.Single(t => t.CanonicalKey == "codex").BadgeCount);

        // Standalone --notify --status done (no prior Working event) MUST badge immediately and keep message.
        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("default", "Stop", @"D:\work\isla", message: "All green", agent: "codex"));
        var codexTile = vm.Tiles.Single(t => t.CanonicalKey == "codex");
        Assert.Equal(1, codexTile.BadgeCount);
        Assert.Equal("All green", Assert.Single(codexTile.PeekItems).Body);

        // Clearing the peek clears the badge; a second Stop on "default" badges again.
        vm.ClickTileCommand.Execute(codexTile);
        vm.ClearPeekingTileCommand.Execute(null);
        Assert.Equal(0, vm.Tiles.Single(t => t.CanonicalKey == "codex").BadgeCount);

        clock.Now += TimeSpan.FromSeconds(5);
        claudeSource.Emit(MakeClaudeEvent("default", "Stop", @"D:\work\isla", message: "Deploy done", agent: "codex"));
        codexTile = vm.Tiles.Single(t => t.CanonicalKey == "codex");
        Assert.Equal(1, codexTile.BadgeCount);
        Assert.Equal("Deploy done", Assert.Single(codexTile.PeekItems).Body);
    }

    [Fact]
    public void Regressions_back_host_fallback_live_peek_open_window_ai_merge_and_empty_hint()
    {
        var (emptyVm, _, _) = CreateSut();
        Assert.True(emptyVm.HasNoWatchedApps);

        recentApps.HostWindowResolver = project => project == "api" ? new IntPtr(0x77) : new IntPtr(0x55);
        recentApps.Items.Add(MakeApp(0x50, "Antigravity", "Antigravity", 1, "Antigravity"));

        var (vm, _, _) = CreateSut(
            Watch("claude", "Claude"),
            Watch("antigravity", "Antigravity"),
            Watch("discord", "Discord"));
        Assert.False(vm.HasNoWatchedApps);

        // Antigravity open window merges with Antigravity AI session on the SAME tile.
        claudeSource.Emit(MakeClaudeEvent("ag-1", "PermissionRequest", @"D:\work\isla", message: "Approve", agent: "antigravity"));
        var agTile = vm.Tiles.Single(t => t.CanonicalKey == "antigravity");
        Assert.Equal(new IntPtr(0x50), agTile.Hwnd);
        Assert.Equal(1, agTile.BadgeCount);

        // Claude CLI (no Claude Desktop window) falls back to FindBestClaudeHostWindow(projectName).
        claudeSource.Emit(MakeClaudeEvent("cl-1", "PermissionRequest", @"D:\work\api", toolName: "Edit", agent: "claude"));
        var claudeTile = vm.Tiles.Single(t => t.CanonicalKey == "claude");
        vm.ClickTileCommand.Execute(claudeTile);
        vm.BackCommand.Execute(null);
        Assert.False(vm.IsPeeking);
        Assert.Equal(1, vm.Tiles.Single(t => t.CanonicalKey == "claude").BadgeCount);

        vm.ClickTileCommand.Execute(vm.Tiles.Single(t => t.CanonicalKey == "claude"));
        vm.OpenPeekItemCommand.Execute(Assert.Single(vm.PeekingTile!.PeekItems));
        Assert.Equal("api", recentApps.HostLookupQueries.Last());
        Assert.Equal(new IntPtr(0x77), activator.ActivatedHwnds.Last());

        // PeekingTile updates live on incoming notifications and auto-closes when cleared externally.
        notifications.Items.Add(MakeNotif(1, "Discord", "Discord", 1, "Ping 1", "A"));
        notifications.RaiseChanged();
        vm.ClickTileCommand.Execute(vm.Tiles.Single(t => t.CanonicalKey == "discord"));
        Assert.Equal(1, vm.PeekingTile!.BadgeCount);

        notifications.RaiseAdded(MakeNotif(2, "Discord", "com.squirrel.Discord.Discord", 2, "Ping 2", "B"));
        Assert.Equal(2, vm.PeekingTile!.BadgeCount);

        notifications.Items.Clear();
        notifications.RaiseChanged();
        Assert.False(vm.IsPeeking);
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
    public void Tile_icon_prefers_exe_icon_over_cached_candidate_and_falls_back_to_aumid_icon_for_store_apps()
    {
        var exeIcon = CreateDummyIcon();
        var shortcutIcon = CreateDummyIcon();
        var codexIcon = CreateDummyIcon();

        catalog.Candidates.Add(new NotificationAppCandidate(
            CanonicalKey: "edge",
            DisplayName: "Edge",
            AppUserModelId: "MSEdge",
            ExecutablePath: @"C:\StartMenu\Microsoft Edge.lnk",
            Icon: shortcutIcon,
            SupportsLiveHooks: false,
            SourceKind: NotificationSourceKind.Notifications));

        var clockVm = new ClockBatteryWidgetViewModel(clock, battery, []);
        var claudeVm = new ClaudeCodeWidgetViewModel(claudeSource, clock, new FakeSound(), () => false);
        var vm = new GeneralSpaceViewModel(
            clockVm,
            recentApps,
            notifications,
            claudeVm,
            activator,
            _ => null,
            [
                Watch("edge", "Edge", aumid: "MSEdge", exePath: @"C:\Program Files\Edge\msedge.exe"),
                Watch("codex", "Codex", aumid: "OpenAI.Codex_2p2nqsd0c76g0!App", exePath: null),
            ],
            catalog,
            hookController,
            launcher,
            fileIconFor: path => path == @"C:\Program Files\Edge\msedge.exe" ? exeIcon : null,
            aumidIconFor: aumid => aumid == "OpenAI.Codex_2p2nqsd0c76g0!App" ? codexIcon : null);

        // Even after opening the picker (which caches shortcut icons for candidates), Edge keeps its clean exe icon.
        vm.OpenPickerCommand.Execute(null);
        vm.ClosePickerCommand.Execute(null);

        var edgeTile = vm.Tiles.Single(t => t.CanonicalKey == "edge");
        var codexTile = vm.Tiles.Single(t => t.CanonicalKey == "codex");
        Assert.Same(exeIcon, edgeTile.Icon);
        Assert.Same(codexIcon, codexTile.Icon);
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
