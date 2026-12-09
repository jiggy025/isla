using System.Text.Json;
using Isla.Audio;
using Isla.Hook;
using Isla.Settings;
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
        public void PlayChime() { }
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

        public Request(string requestId, string sessionId, string tool = "Bash", string summary = "git status", bool complete = true)
        {
            var evt = new ClaudeHookEvent(
                sessionId, @"D:\work\isla", "PermissionRequest", null, tool, null,
                DateTimeOffset.UnixEpoch, "claude", requestId, summary, complete);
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

    private readonly FakeClock clock = new(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.FromHours(8)));
    private readonly FakeSource source = new();

    private ClaudeCodeWidgetViewModel Make() =>
        new(source, clock, new FakeSound(), () => false);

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
        public bool ClaudeConnected { get; set; }
        public int EnsureCalls { get; private set; }
        public bool SupportsHooks(string canonicalKey) => canonicalKey == HookFraming.DefaultAgent;
        public bool IsConnected(string canonicalKey) => canonicalKey == HookFraming.DefaultAgent && ClaudeConnected;
        public bool Connect(string canonicalKey, out string? error) { error = null; return true; }
        public bool Disconnect(string canonicalKey, out string? error) { error = null; return true; }
        public bool EnsurePermissionTimeout(out string? error)
        {
            error = null;
            EnsureCalls++;
            return true;
        }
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
}
