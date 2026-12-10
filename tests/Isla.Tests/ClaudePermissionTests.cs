using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Isla.Audio;
using Isla.Hook;
using Isla.Island;
using Isla.Settings;
using Isla.Widgets;
using Isla.Widgets.Claude;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.General;

namespace Isla.Tests;

public class ClaudePermissionTests
{
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private sealed class FakeSound : ISoundPlayer
    {
        public int Chimes { get; private set; }
        public void PlayChime() => Chimes++;
        public void SetNoise(NoiseKind kind) { }
    }

    private sealed class FakeSource : IClaudeEventSource
    {
        public event EventHandler<ClaudeHookEvent>? EventReceived;
        public event EventHandler<PendingPermission>? PermissionRequested;
        public void Emit(ClaudeHookEvent evt) => EventReceived?.Invoke(this, evt);
        public void Request(PendingPermission p) => PermissionRequested?.Invoke(this, p);
    }

    /// <summary>A real <see cref="PendingPermission"/> whose "pipe" is a MemoryStream we can read back.</summary>
    private sealed class Request
    {
        private readonly MemoryStream written = new();

        public Request(string requestId, string sessionId, string tool = "Bash", string summary = "git status", bool complete = true, string? description = null)
        {
            var evt = new ClaudeHookEvent(
                sessionId, @"D:\work\isla", "PermissionRequest", null, tool, null,
                DateTimeOffset.UnixEpoch, "claude", requestId, summary, complete, description);
            Pending = new PendingPermission(evt, written, null);
            Pending.Closed += (_, _) => ClosedCount++;
        }

        public PendingPermission Pending { get; }
        public int ClosedCount { get; private set; }

        public string? Decision
        {
            get
            {
                var text = System.Text.Encoding.UTF8.GetString(written.ToArray()).Trim();
                if (text.Length == 0)
                {
                    return null;
                }

                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.GetProperty("decision").GetString();
            }
        }
    }

    [Fact]
    public void Peek_title_leads_with_the_ai_and_project_and_keeps_the_full_command()
    {
        var request = new PermissionRequestViewModel(
            new Request("r1", "s1", tool: "PowerShell", summary: "New-Item -ItemType Directory -Path \"D:\\a\\b\"").Pending);

        Assert.Equal("Claude needs you · isla", request.PeekTitle); // cwd D:\work\isla
        Assert.Equal("New-Item -ItemType Directory -Path \"D:\\a\\b\"", request.Summary); // shown whole, no tool name
    }

    [Fact]
    public void Peek_line_prefers_claudes_description_and_falls_back_to_the_command()
    {
        var described = new PermissionRequestViewModel(
            new Request("r1", "s1", tool: "PowerShell", summary: "New-Item x", description: "Create an empty test folder").Pending);
        Assert.Equal("Create an empty test folder", described.PeekDetail);

        var plain = new PermissionRequestViewModel(new Request("r2", "s1", tool: "Edit", summary: @"D:\a\b.cs").Pending);
        Assert.Equal(@"D:\a\b.cs", plain.PeekDetail);
    }

    private readonly FakeClock clock = new(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.FromHours(8)));
    private readonly FakeSound sound = new();
    private readonly FakeSource source = new();

    private ClaudeCodeWidgetViewModel Make(bool alertSoundOn = false) =>
        new(source, clock, sound, () => alertSoundOn);

    private void Emit(string session, string eventName, string? notificationType = null) =>
        source.Emit(new ClaudeHookEvent(session, @"D:\work\isla", eventName, notificationType, null, null, clock.Now));

    [Fact]
    public void Request_adds_row_and_session_needs_you()
    {
        var vm = Make();
        var r = new Request("r1", "s1", "Bash", "dotnet build");

        source.Request(r.Pending);

        var session = Assert.Single(vm.Sessions);
        Assert.Equal(ClaudeSessionStatus.NeedsYou, session.Status);
        var row = Assert.Single(session.PendingPermissions);
        Assert.Equal("Bash", row.ToolName);
        Assert.Equal("dotnet build", row.Summary);
        Assert.Equal(@"D:\work\isla", row.Cwd);
        Assert.True(row.CanApprove);
        Assert.Null(r.Decision);
    }

    [Fact]
    public void Incomplete_summary_cannot_be_approved_but_can_be_denied()
    {
        var vm = Make();
        var r = new Request("r1", "s1", complete: false);
        source.Request(r.Pending);

        var row = vm.Sessions.Single().PendingPermissions.Single();
        Assert.False(row.CanApprove);
        Assert.False(row.ApproveCommand.CanExecute(null));
        Assert.True(row.DenyCommand.CanExecute(null));
        row.ApproveCommand.Execute(null);
        Assert.Null(r.Decision);
        Assert.Single(vm.Sessions.Single().PendingPermissions);

        row.DenyCommand.Execute(null);
        Assert.Equal("deny", r.Decision);
    }

    [Fact]
    public void Two_requests_route_their_own_replies()
    {
        var vm = Make();
        var a = new Request("a", "s1", summary: "ls");
        var b = new Request("b", "s1", summary: "rm x");
        source.Request(a.Pending);
        source.Request(b.Pending);

        var session = vm.Sessions.Single();
        Assert.Equal(2, session.PendingPermissions.Count);
        var rowA = session.PendingPermissions.Single(x => x.Summary == "ls");
        var rowB = session.PendingPermissions.Single(x => x.Summary == "rm x");

        rowB.DenyCommand.Execute(null);

        Assert.Null(a.Decision);
        Assert.Equal("deny", b.Decision);
        Assert.Same(rowA, Assert.Single(session.PendingPermissions));

        rowA.ApproveCommand.Execute(null);
        Assert.Equal("allow", a.Decision);
        Assert.Empty(session.PendingPermissions);
    }

    [Fact]
    public void Approve_sends_allow_and_removes_row()
    {
        var vm = Make();
        var r = new Request("r1", "s1");
        source.Request(r.Pending);

        vm.Sessions.Single().PendingPermissions.Single().ApproveCommand.Execute(null);

        Assert.Equal("allow", r.Decision);
        Assert.Empty(vm.Sessions.Single().PendingPermissions);
    }

    [Fact]
    public void Deny_sends_deny()
    {
        var vm = Make();
        var r = new Request("r1", "s1");
        source.Request(r.Pending);

        vm.Sessions.Single().PendingPermissions.Single().DenyCommand.Execute(null);

        Assert.Equal("deny", r.Decision);
        Assert.Empty(vm.Sessions.Single().PendingPermissions);
    }

    private sealed class BrokenPipeStream : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("pipe is broken");
    }

    [Fact]
    public void Dead_pipe_still_removes_row()
    {
        var vm = Make();
        var evt = new ClaudeHookEvent(
            "s1", @"D:\work\isla", "PermissionRequest", null, "Bash", null,
            DateTimeOffset.UnixEpoch, "claude", "r1", "ls", true);
        var pending = new PendingPermission(evt, new BrokenPipeStream(), null);
        source.Request(pending);

        var session = vm.Sessions.Single();
        session.PendingPermissions.Single().ApproveCommand.Execute(null);

        Assert.Empty(session.PendingPermissions);
    }

    [Fact]
    public void Closed_removes_row_without_reply()
    {
        var vm = Make();
        var r = new Request("r1", "s1");
        source.Request(r.Pending);

        r.Pending.RaiseClosed();

        Assert.Empty(vm.Sessions.Single().PendingPermissions);
        Assert.Null(r.Decision);
    }

    [Theory]
    [InlineData("Stop")]
    [InlineData("StopFailure")]
    [InlineData("UserPromptSubmit")]
    [InlineData("SessionEnd")]
    public void Turn_end_clears_and_sends_none(string eventName)
    {
        var vm = Make();
        var r = new Request("r1", "s1");
        source.Request(r.Pending);
        var session = vm.Sessions.Single();

        Emit("s1", eventName);

        Assert.Empty(session.PendingPermissions);
        Assert.Equal("none", r.Decision);
    }

    [Fact]
    public void Stop_clears_and_sends_none_only_for_its_own_session()
    {
        var vm = Make();
        var mine = new Request("r1", "s1");
        var other = new Request("r2", "s2");
        source.Request(mine.Pending);
        source.Request(other.Pending);

        Emit("s1", "Stop");

        Assert.Equal("none", mine.Decision);
        Assert.Null(other.Decision);
        Assert.Single(vm.Sessions.Single(s => s.SessionId == "s2").PendingPermissions);
    }

    [Theory]
    [InlineData("Notification")]
    [InlineData("PreToolUse")]
    [InlineData("PostToolUse")]
    public void Notification_and_PostToolUse_do_not_clear(string eventName)
    {
        var vm = Make();
        var r = new Request("r1", "s1");
        source.Request(r.Pending);

        Emit("s1", eventName, eventName == "Notification" ? "permission_prompt" : null);

        Assert.Single(vm.Sessions.Single().PendingPermissions);
        Assert.Null(r.Decision);
    }

    [Fact]
    public void Disabled_answers_none_immediately()
    {
        var vm = Make();
        vm.IsApproveEnabled = false;
        var r = new Request("r1", "s1");

        source.Request(r.Pending);

        Assert.Equal("none", r.Decision);
        Assert.True(vm.Sessions.Count == 0 || vm.Sessions.All(s => s.PendingPermissions.Count == 0));
    }

    [Fact]
    public void Disabling_clears_existing_pending_requests_and_answers_none()
    {
        var vm = Make();
        var r1 = new Request("r1", "s1", summary: "git status");
        var r2 = new Request("r2", "s2", summary: "dotnet test");
        source.Request(r1.Pending);
        source.Request(r2.Pending);

        Assert.NotNull(vm.LatestPermission);

        vm.IsApproveEnabled = false;

        Assert.Equal("none", r1.Decision);
        Assert.Equal("none", r2.Decision);
        Assert.All(vm.Sessions, s => Assert.Empty(s.PendingPermissions));
        Assert.Null(vm.LatestPermission);
    }

    [Fact]
    public void Dismissing_a_session_answers_its_requests_none()
    {
        var vm = Make();
        var r = new Request("r1", "s1");
        source.Request(r.Pending);

        vm.DismissCommand.Execute(vm.Sessions.Single());

        Assert.Equal("none", r.Decision);
    }

    [Fact]
    public void Pruning_a_session_answers_its_requests_none()
    {
        var vm = Make();
        var r = new Request("r1", "s1");
        source.Request(r.Pending);

        clock.Now = clock.Now.AddHours(3);
        vm.PruneStale();

        Assert.Empty(vm.Sessions);
        Assert.Equal("none", r.Decision);
    }

    private sealed class FakeHookController : IAiHookController
    {
        public bool EnsureResult { get; set; } = true;
        public string? EnsureError { get; set; }
        public bool ClaudeConnected { get; set; }
        public int EnsureCalls { get; private set; }
        public bool SupportsHooks(string canonicalKey) => canonicalKey == HookFraming.DefaultAgent;
        public bool IsConnected(string canonicalKey) => canonicalKey == HookFraming.DefaultAgent && ClaudeConnected;
        public bool Connect(string canonicalKey, out string? error) { error = null; return true; }
        public bool Disconnect(string canonicalKey, out string? error) { error = null; return true; }
        public bool EnsurePermissionTimeout(out string? error)
        {
            error = EnsureError;
            EnsureCalls++;
            return EnsureResult;
        }
    }

    private sealed class FakeOtherWidget(string id, int priority = 50) : ObservableObject, IWidget
    {
        public string Id => id;
        public string Title => id;
        public int Priority => priority;
        public bool IsActive => true;
    }

    private sealed class HangingPipeStream : MemoryStream
    {
        private readonly TaskCompletionSource writeBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(writeBlocked.Task.WaitAsync(cancellationToken));

        public void Release() => writeBlocked.TrySetResult();
    }

    [Fact]
    public void App_sync_ensures_timeout_on_startup_and_when_switched_on_and_disables_immediately()
    {
        var vm = Make();
        var hooks = new FakeHookController { ClaudeConnected = true };
        var settings = new AppSettings();

        // Startup with default (null -> true) and connected hooks: ensures timeout.
        App.SyncClaudeApproval(settings, vm, hooks, onStartup: true);
        Assert.True(vm.IsApproveEnabled);
        Assert.Equal(1, hooks.EnsureCalls);

        // Unrelated re-apply while already on: no extra timeout check.
        App.SyncClaudeApproval(settings, vm, hooks);
        Assert.Equal(1, hooks.EnsureCalls);

        // Pending request gets "none" as soon as switch turns off.
        var r = new Request("r1", "s1");
        source.Request(r.Pending);
        settings.ApproveFromIsland = false;
        App.SyncClaudeApproval(settings, vm, hooks);
        Assert.False(vm.IsApproveEnabled);
        Assert.Equal("none", r.Decision);
        Assert.Equal(1, hooks.EnsureCalls);

        // Turning switch back on ensures timeout again when connected.
        settings.ApproveFromIsland = true;
        App.SyncClaudeApproval(settings, vm, hooks);
        Assert.True(vm.IsApproveEnabled);
        Assert.Equal(2, hooks.EnsureCalls);

        // Not connected -> never calls EnsurePermissionTimeout.
        hooks.ClaudeConnected = false;
        settings.ApproveFromIsland = false;
        App.SyncClaudeApproval(settings, vm, hooks);
        settings.ApproveFromIsland = true;
        App.SyncClaudeApproval(settings, vm, hooks);
        Assert.Equal(2, hooks.EnsureCalls);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("deny")]
    [InlineData("closed")]
    public void Completing_single_request_transitions_session_to_working_and_clears_alert_state(string outcome)
    {
        var vm = Make();
        var r = new Request("r1", "s1", "Bash", "dotnet test");
        source.Request(r.Pending);

        var session = Assert.Single(vm.Sessions);
        Assert.Equal(ClaudeSessionStatus.NeedsYou, session.Status);
        Assert.True(vm.IsActive);
        Assert.Same(session, vm.LatestPeek);
        Assert.NotNull(vm.LatestPermission);

        // LatestPeek must already clear before LatestPermission turns null so ClaudePeekView never flashes stale data.
        ClaudeSessionViewModel? peekWhenPermissionCleared = session;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ClaudeCodeWidgetViewModel.LatestPermission) && vm.LatestPermission is null)
            {
                peekWhenPermissionCleared = vm.LatestPeek;
            }
        };

        clock.Now += TimeSpan.FromSeconds(5);
        switch (outcome)
        {
            case "approve":
                session.PendingPermissions.Single().ApproveCommand.Execute(null);
                break;
            case "deny":
                session.PendingPermissions.Single().DenyCommand.Execute(null);
                break;
            case "closed":
                r.Pending.RaiseClosed();
                break;
        }

        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("Working", session.Detail);
        Assert.Equal(clock.Now, session.UpdatedAt);
        Assert.Empty(session.PendingPermissions);
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Null(vm.LatestPeek);
        Assert.Null(vm.LatestPermission);
        Assert.Null(peekWhenPermissionCleared);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("deny")]
    [InlineData("closed")]
    public void With_two_requests_answering_first_keeps_NeedsYou_until_second_finishes(string outcome)
    {
        var vm = Make();
        var r1 = new Request("r1", "s1", "Bash", "one");
        var r2 = new Request("r2", "s1", "Edit", "two");
        source.Request(r1.Pending);
        clock.Now += TimeSpan.FromSeconds(1);
        source.Request(r2.Pending);

        var session = Assert.Single(vm.Sessions);
        var row1 = session.PendingPermissions[0];
        var row2 = session.PendingPermissions[1];

        row1.ApproveCommand.Execute(null);

        Assert.Equal(ClaudeSessionStatus.NeedsYou, session.Status);
        Assert.True(vm.IsActive);
        Assert.Same(session, vm.LatestPeek);
        Assert.Same(row2, vm.LatestPermission);
        Assert.Same(row2, Assert.Single(session.PendingPermissions));

        clock.Now += TimeSpan.FromSeconds(5);
        switch (outcome)
        {
            case "approve":
                row2.ApproveCommand.Execute(null);
                break;
            case "deny":
                row2.DenyCommand.Execute(null);
                break;
            case "closed":
                r2.Pending.RaiseClosed();
                break;
        }

        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("Working", session.Detail);
        Assert.Empty(session.PendingPermissions);
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Null(vm.LatestPeek);
        Assert.Null(vm.LatestPermission);
    }

    [Fact]
    public void Disabling_approval_clears_pending_rows_without_flipping_NeedsYou_to_Working()
    {
        var vm = Make();
        var r = new Request("r1", "s1", "Bash", "dotnet test");
        source.Request(r.Pending);
        var session = Assert.Single(vm.Sessions);

        vm.IsApproveEnabled = false;

        Assert.Equal("none", r.Decision);
        Assert.Empty(session.PendingPermissions);
        Assert.Null(vm.LatestPermission);
        Assert.Equal(ClaudeSessionStatus.NeedsYou, session.Status);
        Assert.True(vm.IsActive);
        Assert.Same(session, vm.LatestPeek);
        Assert.Equal("isla needs you", vm.CollapsedText);
    }

    [Fact]
    public void Finishing_last_request_ends_claude_peek_automatically_and_keeps_other_peeks_alive()
    {
        var vm = Make();
        var media = new FakeOtherWidget("media");
        var island = new IslandViewModel([new FakeOtherWidget("clock", 10), media, vm]);
        island.SetVisibleWidgets(["clock", "media"], ["claude"]);
        App.AttachClaudePeekAutoEnd(island, vm);

        // Single request opens peek; Approve ends peek immediately.
        var r1 = new Request("r1", "s1", "Bash", "ls");
        source.Request(r1.Pending);
        Assert.Equal(IslandState.Peek, island.State);
        Assert.Same(vm, island.PeekWidget);

        vm.Sessions.Single().PendingPermissions.Single().ApproveCommand.Execute(null);
        Assert.Equal(IslandState.Collapsed, island.State);

        // Two requests: answering first keeps peek; answering second ends peek.
        var r2 = new Request("r2", "s1", "Bash", "one");
        var r3 = new Request("r3", "s1", "Edit", "two");
        source.Request(r2.Pending);
        source.Request(r3.Pending);
        Assert.Equal(IslandState.Peek, island.State);
        vm.Sessions.Single().PendingPermissions[0].DenyCommand.Execute(null);
        Assert.Equal(IslandState.Peek, island.State);
        r3.Pending.RaiseClosed();
        Assert.Equal(IslandState.Collapsed, island.State);

        // Disabling approval keeps peek open for plain NeedsYou until PostToolUse arrives.
        var r4 = new Request("r4", "s1", "Bash", "pwd");
        source.Request(r4.Pending);
        Assert.Equal(IslandState.Peek, island.State);
        vm.IsApproveEnabled = false;
        Assert.Equal(IslandState.Peek, island.State);
        Emit("s1", "PostToolUse");
        Assert.Equal(IslandState.Collapsed, island.State);

        // Active approval peek cannot be displaced by a transient media peek;
        // once approval ends, an unrelated media peek stays open when Claude changes state.
        vm.IsApproveEnabled = true;
        var r5 = new Request("r5", "s1", "Bash", "git status");
        source.Request(r5.Pending);
        Assert.True(vm.KeepPeekOpen);
        island.Peek(media);
        Assert.Same(vm, island.PeekWidget);

        r5.Pending.RaiseClosed();
        Assert.False(vm.KeepPeekOpen);
        Assert.Equal(IslandState.Collapsed, island.State);

        island.Peek(media);
        Assert.Same(media, island.PeekWidget);
        Emit("s1", "Stop");
        Assert.Equal(IslandState.Peek, island.State);
        Assert.Same(media, island.PeekWidget);
    }

    [Fact]
    public void Permission_request_after_EventReceived_still_raises_PeekRequested_without_duplicate_chime()
    {
        var vm = Make(alertSoundOn: true);
        var peekCount = 0;
        vm.PeekRequested += (_, _) => peekCount++;

        // Mirrors real ClaudePipeServer order: plain EventReceived arrives first, then PermissionRequested.
        Emit("s1", "PermissionRequest", "PowerShell");
        Assert.Equal(1, peekCount);
        Assert.Equal(1, sound.Chimes);

        var r1 = new Request("r1", "s1", "PowerShell", "Get-ChildItem");
        source.Request(r1.Pending);
        Assert.True(vm.KeepPeekOpen);
        Assert.Equal(2, peekCount);
        Assert.Equal(1, sound.Chimes); // no duplicate chime

        // A second concurrent request also re-requests the peek cleanly.
        var r2 = new Request("r2", "s1", "Bash", "git status");
        source.Request(r2.Pending);
        Assert.Equal(3, peekCount);
        Assert.Equal(1, sound.Chimes);
    }

    [Fact]
    public void Parallel_PostToolUse_while_request_pending_preserves_IsActive_CollapsedText_and_FocusAgentKey()
    {
        var vm = Make();
        var r = new Request("r1", "s1", "Bash", "dotnet test");
        source.Request(r.Pending);

        clock.Now += TimeSpan.FromSeconds(5);
        Emit("s1", "PostToolUse");

        clock.Now += TimeSpan.FromSeconds(5);
        source.Emit(new ClaudeHookEvent("ag1", @"D:\work\other", "UserPromptSubmit", null, null, null, clock.Now, "antigravity"));

        var claudeSession = vm.Sessions.Single(s => s.SessionId == "s1");
        Assert.True(vm.IsActive);
        Assert.Equal("isla needs you", vm.CollapsedText);
        Assert.Same(claudeSession, vm.LatestPeek);
        Assert.Equal("claude", vm.FocusAgentKey);

        // Once that pending request finishes, derived state clears and FocusAgentKey moves to the newer session.
        claudeSession.PendingPermissions.Single().ApproveCommand.Execute(null);
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Null(vm.LatestPeek);
        Assert.Equal("antigravity", vm.FocusAgentKey);
    }

    [Fact]
    public void TrySend_rejects_invalid_decisions_without_marking_sent()
    {
        var r = new Request("r1", "s1");

        Assert.False(r.Pending.TrySend("maybe"));
        Assert.False(r.Pending.TrySend(""));
        Assert.False(r.Pending.TrySend("ALLOW"));
        Assert.False(r.Pending.IsClosed);
        Assert.Equal(0, r.ClosedCount);
        Assert.Null(r.Decision);

        Assert.True(r.Pending.TrySend("allow"));
        Assert.Equal("allow", r.Decision);
        Assert.True(r.Pending.IsClosed);
        Assert.Equal(1, r.ClosedCount);
    }

    [Fact]
    public void TrySend_write_failure_and_timeout_fire_Closed_and_complete_Replied()
    {
        var evt = new ClaudeHookEvent(
            "s1", @"D:\work\isla", "PermissionRequest", null, "Bash", null,
            DateTimeOffset.UnixEpoch, "claude", "r1", "ls", true);

        // Exception path
        var broken = new PendingPermission(evt, new BrokenPipeStream(), null);
        var brokenClosed = 0;
        broken.Closed += (_, _) => brokenClosed++;

        Assert.False(broken.TrySend("allow"));
        Assert.True(broken.Replied.IsCompleted);
        Assert.True(broken.IsClosed);
        Assert.Equal(1, brokenClosed);

        // Timeout path
        var hangingStream = new HangingPipeStream();
        try
        {
            var timedOut = new PendingPermission(evt, hangingStream, null, TimeSpan.FromMilliseconds(30));
            var timedOutClosed = 0;
            timedOut.Closed += (_, _) => timedOutClosed++;

            Assert.False(timedOut.TrySend("deny"));
            Assert.True(timedOut.Replied.IsCompleted);
            Assert.True(timedOut.IsClosed);
            Assert.Equal(1, timedOutClosed);
        }
        finally
        {
            hangingStream.Release();
        }
    }

    [Fact]
    public void Already_closed_PendingPermission_leaves_no_zombie_row()
    {
        var vm = Make();
        var r = new Request("r1", "s1");
        r.Pending.RaiseClosed();
        Assert.True(r.Pending.IsClosed);

        // Direct PermissionRequestViewModel construction on an already-closed request starts finished.
        var row = new PermissionRequestViewModel(r.Pending);
        Assert.True(row.IsFinished);
        row.ApproveCommand.Execute(null);
        row.DenyCommand.Execute(null);
        Assert.Null(r.Decision);

        // Request arriving already closed creates no session or row.
        source.Request(r.Pending);
        Assert.Empty(vm.Sessions);
        Assert.Null(vm.LatestPermission);
        Assert.False(vm.IsActive);

        // Even with an existing Working session, an already-closed request neither adds a row nor flips status.
        Emit("s1", "UserPromptSubmit");
        var session = Assert.Single(vm.Sessions);
        source.Request(r.Pending);
        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Empty(session.PendingPermissions);
        Assert.Null(vm.LatestPermission);
    }

    [Fact]
    public void DisplayTitle_guards_blank_tool_name_and_blank_summary()
    {
        var blankTool = new PermissionRequestViewModel(new Request("r1", "s1", tool: "", summary: "dotnet test").Pending);
        Assert.Equal("dotnet test", blankTool.DisplayTitle);

        var whitespaceTool = new PermissionRequestViewModel(new Request("r2", "s1", tool: "   ", summary: "git status").Pending);
        Assert.Equal("git status", whitespaceTool.DisplayTitle);

        var blankSummary = new PermissionRequestViewModel(new Request("r3", "s1", tool: "Bash", summary: "").Pending);
        Assert.Equal("Bash", blankSummary.DisplayTitle);

        var bothBlank = new PermissionRequestViewModel(new Request("r4", "s1", tool: "", summary: "").Pending);
        Assert.Equal("Needs approval", bothBlank.DisplayTitle);

        var bothPresent = new PermissionRequestViewModel(new Request("r5", "s1", tool: "Bash", summary: "ls").Pending);
        Assert.Equal("Bash: ls", bothPresent.DisplayTitle);
    }

    [Fact]
    public void App_sync_logs_error_when_EnsurePermissionTimeout_fails()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "IslaAppSyncLogTests", Guid.NewGuid().ToString("N"));
        try
        {
            var log = new ErrorLog(tempDir);
            var vm = Make();
            var hooks = new FakeHookController
            {
                ClaudeConnected = true,
                EnsureResult = false,
                EnsureError = "permission denied writing settings.json",
            };

            App.SyncClaudeApproval(new AppSettings(), vm, hooks, onStartup: true, log: log);

            var logPath = Path.Combine(tempDir, "error.log");
            Assert.True(File.Exists(logPath));
            Assert.Contains("permission denied writing settings.json", File.ReadAllText(logPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
