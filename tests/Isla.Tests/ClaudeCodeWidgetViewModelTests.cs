using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Isla.Audio;
using Isla.Settings;
using Isla.Widgets;
using Isla.Widgets.Claude;
using Isla.Widgets.ClockBattery;

namespace Isla.Tests;

public class ClaudeCodeWidgetViewModelTests
{
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private sealed class FakeSound : ISoundPlayer
    {
        public int ChimeCount { get; private set; }
        public void PlayChime() => ChimeCount++;
        public void SetNoise(NoiseKind kind) { }
    }

    private sealed class FakeClaudeEventSource : IClaudeEventSource
    {
        public event EventHandler<ClaudeHookEvent>? EventReceived;
        public event EventHandler<PendingPermission>? PermissionRequested { add { } remove { } }
        public void Emit(ClaudeHookEvent evt) => EventReceived?.Invoke(this, evt);
    }

    private readonly FakeClock clock = new(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.FromHours(8)));
    private readonly FakeSound sound = new();
    private readonly FakeClaudeEventSource source = new();
    private bool alertSoundOn = true;
    private int peeks;

    private ClaudeCodeWidgetViewModel Make()
    {
        var vm = new ClaudeCodeWidgetViewModel(source, clock, sound, () => alertSoundOn);
        vm.PeekRequested += (_, _) => peeks++;
        return vm;
    }

    private ClaudeHookEvent Evt(
        string sessionId,
        string eventName,
        string cwd = @"D:\work\isla",
        string? notificationType = null,
        string? toolName = null,
        string? message = null,
        string agent = "claude") =>
        new(sessionId, cwd, eventName, notificationType, toolName, message, clock.Now, agent);

    // ---- Page-less: sessions are listed in General; this widget only alerts ----

    [Fact]
    public void Claude_widget_has_no_page() =>
        Assert.False(((IWidget)Make()).HasPage);

    [Fact]
    public void FocusAgentKey_prefers_newest_needs_you_session()
    {
        var vm = Make();

        source.Emit(Evt("s1", "UserPromptSubmit", agent: "antigravity"));
        clock.Now = clock.Now.AddMinutes(1);
        source.Emit(Evt("s2", "PermissionRequest", toolName: "Edit", agent: "claude"));
        clock.Now = clock.Now.AddMinutes(1);
        source.Emit(Evt("s3", "UserPromptSubmit", agent: "antigravity")); // newer, but only working

        Assert.Equal(vm.Sessions.Single(s => s.SessionId == "s2").AgentKey, vm.FocusAgentKey);
    }

    [Fact]
    public void FocusAgentKey_falls_back_to_newest_session_then_null()
    {
        var vm = Make();
        Assert.Null(vm.FocusAgentKey);

        source.Emit(Evt("s1", "UserPromptSubmit", agent: "claude"));
        clock.Now = clock.Now.AddMinutes(1);
        source.Emit(Evt("s2", "UserPromptSubmit", agent: "antigravity"));

        Assert.Equal(vm.Sessions.Single(s => s.SessionId == "s2").AgentKey, vm.FocusAgentKey);
    }

    [Fact]
    public void Prompt_and_stop_move_session_through_working_and_done_without_claiming_pill()
    {
        var vm = Make();

        Assert.Equal(WidgetIds.Claude, vm.Id);
        Assert.Equal("AI Sessions", vm.Title);
        Assert.Equal(WidgetPriority.ClaudeNeedsYou, vm.Priority);
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Null(vm.LatestPeek);

        source.Emit(Evt("s1", "UserPromptSubmit"));

        var session = Assert.Single(vm.Sessions);
        Assert.Equal("s1", session.SessionId);
        Assert.Equal("isla", session.ProjectName);
        Assert.Equal(@"D:\work\isla", session.Cwd);
        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("Working", session.StatusText);
        Assert.Equal("Working", session.Detail);
        Assert.True(session.IsWorking);
        Assert.False(session.IsNeedsYou);
        Assert.False(session.IsDone);
        Assert.Equal(clock.Now, session.UpdatedAt);
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Equal(0, peeks);
        Assert.Equal(0, sound.ChimeCount);

        clock.Now += TimeSpan.FromSeconds(10);
        source.Emit(Evt("s1", "PreToolUse", toolName: "Bash"));
        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("Running Bash", session.Detail);
        Assert.Equal(clock.Now, session.UpdatedAt);

        clock.Now += TimeSpan.FromSeconds(20);
        source.Emit(Evt("s1", "Stop"));
        Assert.Equal(ClaudeSessionStatus.Done, session.Status);
        Assert.Equal("Done", session.StatusText);
        Assert.Equal("Finished", session.Detail);
        Assert.True(session.IsDone);
        Assert.False(session.IsWorking);
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Equal(0, peeks);
        Assert.Equal(0, sound.ChimeCount);
    }

    [Fact]
    public void Permission_request_claims_pill_peeks_and_chimes()
    {
        var vm = Make();

        source.Emit(Evt("s1", "PermissionRequest", cwd: @"D:\repos\api", toolName: "Edit"));

        var session = Assert.Single(vm.Sessions);
        Assert.Equal(ClaudeSessionStatus.NeedsYou, session.Status);
        Assert.Equal("Needs you", session.StatusText);
        Assert.Equal("Approve Edit", session.Detail);
        Assert.True(session.IsNeedsYou);
        Assert.True(vm.IsActive);
        Assert.Equal("api needs you", vm.CollapsedText);
        Assert.Same(session, vm.LatestPeek);
        Assert.Equal(1, peeks);
        Assert.Equal(1, sound.ChimeCount);

        source.Emit(Evt("s2", "PermissionRequest", cwd: @"D:\repos\web"));
        Assert.Equal("Claude · 2 need you", vm.CollapsedText);
        Assert.Equal("Needs approval", vm.LatestPeek!.Detail);
        Assert.Equal(2, peeks);
        Assert.Equal(2, sound.ChimeCount);
    }

    [Fact]
    public void Duplicate_needs_you_events_alert_once()
    {
        var vm = Make();

        source.Emit(Evt("s1", "PermissionRequest", toolName: "Bash"));
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("s1", "Notification", notificationType: "permission_prompt", message: "Allow Bash command?"));
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("s1", "Elicitation", message: "Which option?"));

        Assert.Equal(1, peeks);
        Assert.Equal(1, sound.ChimeCount);
        var session = Assert.Single(vm.Sessions);
        Assert.Equal(ClaudeSessionStatus.NeedsYou, session.Status);
        Assert.Equal("Which option?", session.Detail);
    }

    [Fact]
    public void Idle_prompt_does_not_trigger_needs_you()
    {
        var vm = Make();

        source.Emit(Evt("s1", "UserPromptSubmit"));
        source.Emit(Evt("s1", "Notification", notificationType: "idle_prompt", message: "Claude is waiting for input"));
        source.Emit(Evt("s1", "Notification", notificationType: "auth_success", message: "Authenticated"));
        source.Emit(Evt("s2", "Notification", notificationType: "idle_prompt", message: "Idle"));

        var session = Assert.Single(vm.Sessions);
        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("Working", session.Detail);
        Assert.False(vm.IsActive);
        Assert.Equal(0, peeks);
        Assert.Equal(0, sound.ChimeCount);
    }

    [Fact]
    public void Tool_use_clears_needs_you_back_to_working()
    {
        var vm = Make();

        source.Emit(Evt("s1", "PermissionRequest", toolName: "Write"));
        Assert.True(vm.IsActive);
        Assert.NotNull(vm.LatestPeek);

        clock.Now += TimeSpan.FromSeconds(5);
        source.Emit(Evt("s1", "PostToolUse", toolName: "Write"));

        var session = Assert.Single(vm.Sessions);
        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("Working", session.Detail);
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Null(vm.LatestPeek);

        // Transitioning back to NeedsYou alerts again.
        clock.Now += TimeSpan.FromSeconds(5);
        source.Emit(Evt("s1", "PreToolUse", toolName: "Read"));
        Assert.Equal("Running Read", session.Detail);

        clock.Now += TimeSpan.FromSeconds(5);
        source.Emit(Evt("s1", "PermissionRequest", toolName: "Bash"));
        Assert.Equal(2, peeks);
        Assert.Equal(2, sound.ChimeCount);
        Assert.True(vm.IsActive);
    }

    [Fact]
    public void Alert_sound_and_widget_disabled_gates_are_respected()
    {
        var vm = Make();

        alertSoundOn = false;
        source.Emit(Evt("s1", "PermissionRequest", toolName: "Bash"));
        Assert.Equal(1, peeks);
        Assert.Equal(0, sound.ChimeCount);

        alertSoundOn = true;
        vm.IsAlertingEnabled = false;
        source.Emit(Evt("s2", "Elicitation", message: "Pick target"));
        Assert.Equal(1, peeks);
        Assert.Equal(0, sound.ChimeCount);
        Assert.Equal(2, vm.Sessions.Count);
    }

    [Fact]
    public void Sessions_sort_needs_you_then_working_then_done_and_session_end_removes()
    {
        var vm = Make();

        source.Emit(Evt("done-old", "Stop", cwd: @"D:\p\done-old"));
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("work-old", "UserPromptSubmit", cwd: @"D:\p\work-old"));
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("done-new", "Stop", cwd: @"D:\p\done-new"));
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("need-old", "PermissionRequest", cwd: @"D:\p\need-old"));
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("work-new", "PreToolUse", cwd: @"D:\p\work-new", toolName: "Grep"));
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("need-new", "Elicitation", cwd: @"D:\p\need-new", message: "Confirm?"));

        Assert.Equal(
            ["need-new", "need-old", "work-new", "work-old", "done-new", "done-old"],
            vm.Sessions.Select(s => s.SessionId));

        // Work-old gets an error stop -> moves to top of NeedsYou.
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("work-old", "StopFailure", message: "Rate limit"));

        Assert.Equal(
            ["work-old", "need-new", "need-old", "work-new", "done-new", "done-old"],
            vm.Sessions.Select(s => s.SessionId));

        // SessionEnd removes session and updates active/collapsed state.
        source.Emit(Evt("work-old", "SessionEnd"));
        source.Emit(Evt("need-new", "SessionEnd"));
        source.Emit(Evt("need-old", "SessionEnd"));

        Assert.Equal(["work-new", "done-new", "done-old"], vm.Sessions.Select(s => s.SessionId));
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Null(vm.LatestPeek);
    }

    [Fact]
    public void PruneStale_removes_old_done_and_abandoned_sessions()
    {
        var vm = Make();

        source.Emit(Evt("done-old", "Stop"));
        source.Emit(Evt("work-abandoned", "UserPromptSubmit"));
        source.Emit(Evt("need-abandoned", "PermissionRequest"));

        clock.Now += TimeSpan.FromMinutes(31);
        source.Emit(Evt("done-fresh", "Stop"));
        vm.PruneStale();

        // Done > 30 min removed; Working & NeedsYou < 2 h stay; fresh Done stays.
        Assert.Equal(["need-abandoned", "work-abandoned", "done-fresh"], vm.Sessions.Select(s => s.SessionId));
        Assert.True(vm.IsActive);

        // Advance another 90 min (total 121 min since initial events, 90 min since done-fresh).
        clock.Now += TimeSpan.FromMinutes(90);
        vm.PruneStale();

        Assert.Empty(vm.Sessions);
        Assert.False(vm.IsActive);
        Assert.Equal("", vm.CollapsedText);
        Assert.Null(vm.LatestPeek);
    }

    [Theory]
    [InlineData(@"D:\Jiggy_Files\Isla", "sess-1", "Isla")]
    [InlineData(@"D:\Jiggy_Files\Isla\", "sess-1", "Isla")]
    [InlineData(@"D:\Jiggy_Files\Isla\\", "sess-1", "Isla")]
    [InlineData("/Users/dev/my-app", "sess-1", "my-app")]
    [InlineData("/Users/dev/my-app/", "sess-1", "my-app")]
    [InlineData("repo", "sess-1", "repo")]
    [InlineData("", "sess-1", "sess-1")]
    [InlineData("   ", "sess-1", "sess-1")]
    [InlineData("/", "sess-1", "sess-1")]
    [InlineData(@"C:\", "sess-1", "sess-1")]
    public void ProjectNameFrom_handles_windows_posix_trailing_slash_and_empty(
        string cwd, string sessionId, string expected)
    {
        Assert.Equal(expected, ClaudeCodeWidgetViewModel.ProjectNameFrom(cwd, sessionId));
    }

    [Fact]
    public void SessionStart_adds_ready_done_without_overwriting_existing_session()
    {
        var vm = Make();

        source.Emit(Evt("s1", "SessionStart", cwd: @"D:\repo\alpha"));
        var session = Assert.Single(vm.Sessions);
        Assert.Equal(ClaudeSessionStatus.Done, session.Status);
        Assert.Equal("Ready", session.Detail);
        Assert.False(vm.IsActive);

        clock.Now += TimeSpan.FromSeconds(10);
        source.Emit(Evt("s1", "UserPromptSubmit", cwd: @"D:\repo\alpha"));
        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("alpha", session.ProjectName);

        // An empty cwd must also keep the known project name.
        clock.Now += TimeSpan.FromSeconds(5);
        source.Emit(Evt("s1", "PreToolUse", cwd: "", toolName: "Read"));
        Assert.Equal("alpha", session.ProjectName);

        // A repeated SessionStart must not reset the tracked Working session back to Done.
        clock.Now += TimeSpan.FromSeconds(10);
        source.Emit(Evt("s1", "SessionStart", cwd: @"D:\repo\other"));
        Assert.Equal(ClaudeSessionStatus.Working, session.Status);
        Assert.Equal("Running Read", session.Detail);
        Assert.Equal("alpha", session.ProjectName);
    }

    [Fact]
    public void Notification_elicitation_and_dismiss_cover_remaining_transitions()
    {
        var vm = Make();

        // Generic notification without Working session or without message is ignored.
        source.Emit(Evt("s1", "Notification", message: "Hello"));
        Assert.Empty(vm.Sessions);

        source.Emit(Evt("s1", "SessionStart"));
        source.Emit(Evt("s1", "Notification", message: "Hello while done"));
        Assert.Equal(ClaudeSessionStatus.Done, vm.Sessions[0].Status);

        // While Working, generic notification with non-empty message triggers NeedsYou.
        source.Emit(Evt("s1", "UserPromptSubmit"));
        source.Emit(Evt("s1", "Notification", message: "Custom prompt"));
        Assert.Equal(ClaudeSessionStatus.NeedsYou, vm.Sessions[0].Status);
        Assert.Equal("Custom prompt", vm.Sessions[0].Detail);
        Assert.Equal(1, peeks);

        // ElicitationResult moves back to Working; elicitation_dialog triggers NeedsYou.
        source.Emit(Evt("s1", "ElicitationResult"));
        Assert.Equal(ClaudeSessionStatus.Working, vm.Sessions[0].Status);

        source.Emit(Evt("s1", "Notification", notificationType: "elicitation_dialog"));
        Assert.Equal(ClaudeSessionStatus.NeedsYou, vm.Sessions[0].Status);
        Assert.Equal("Needs input", vm.Sessions[0].Detail);
        Assert.Equal(2, peeks);

        // StopFailure fallback detail when message is null.
        source.Emit(Evt("s2", "StopFailure"));
        Assert.Equal("Stopped with error", vm.Sessions.Single(s => s.SessionId == "s2").Detail);
        Assert.Equal(3, peeks);

        // Dismiss removes the session and falls back LatestPeek to the remaining NeedsYou session.
        vm.DismissCommand.Execute(vm.LatestPeek);
        var remaining = Assert.Single(vm.Sessions);
        Assert.Same(remaining, vm.LatestPeek);
        Assert.True(vm.IsActive);

        vm.DismissCommand.Execute(remaining);
        Assert.Empty(vm.Sessions);
        Assert.Null(vm.LatestPeek);
        Assert.False(vm.IsActive);
    }

    [Fact]
    public void WidgetTemplates_registers_claude_collapsed_and_peek_but_no_page_template()
    {
        var templatesPath = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(CallerPath())!, "..", "..", "src", "Isla", "Island", "WidgetTemplates.xaml"));
        var doc = XDocument.Load(templatesPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var keys = doc.Descendants()
            .Select(e => e.Attribute(x + "Key")?.Value)
            .Where(k => k is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains($"{nameof(ClaudeCodeWidgetViewModel)}.Collapsed", keys);
        Assert.Contains($"{nameof(ClaudeCodeWidgetViewModel)}.Peek", keys);
        Assert.DoesNotContain($"{nameof(ClaudeCodeWidgetViewModel)}.Expanded", keys); // page-less: listed in General
    }

    [Fact]
    public void Multi_agent_sessions_stay_distinct_and_alert_for_antigravity_and_codex()
    {
        var vm = Make();

        source.Emit(Evt("same-id", "UserPromptSubmit", cwd: @"D:\repos\isla", agent: "claude"));
        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("same-id", "PermissionRequest", cwd: @"D:\repos\isla", message: "Approve deploy", agent: "antigravity"));

        Assert.Equal(2, vm.Sessions.Count);
        var agSession = vm.Sessions.Single(s => s.AgentKey == "antigravity");
        var claudeSession = vm.Sessions.Single(s => s.AgentKey == "claude");

        Assert.Equal("Antigravity", agSession.AgentDisplayName);
        Assert.Equal("Claude", claudeSession.AgentDisplayName);
        Assert.Equal(ClaudeSessionStatus.NeedsYou, agSession.Status);
        Assert.Equal(ClaudeSessionStatus.Working, claudeSession.Status);
        Assert.True(vm.IsActive);
        Assert.Equal(1, peeks);
        Assert.Equal(1, sound.ChimeCount);
        Assert.Equal("isla needs you", vm.CollapsedText);

        clock.Now += TimeSpan.FromSeconds(1);
        source.Emit(Evt("default", "PermissionRequest", cwd: @"D:\repos\api", agent: "Codex"));
        Assert.Equal("AI · 2 need you", vm.CollapsedText);
        Assert.Equal("Codex", vm.Sessions.Single(s => s.AgentKey == "codex").AgentDisplayName);
        Assert.Equal(2, peeks);
        Assert.Equal(2, sound.ChimeCount);
    }

    [Fact]
    public void Stop_prompt_and_permission_preserve_custom_messages_and_increment_completed_count()
    {
        var vm = Make();

        source.Emit(Evt("s1", "SessionStart", cwd: @"D:\repos\isla", agent: "codex"));
        var session = Assert.Single(vm.Sessions);
        Assert.Equal(0, session.CompletedCount);

        source.Emit(Evt("s1", "UserPromptSubmit", cwd: @"D:\repos\isla", message: "Building release", agent: "codex"));
        Assert.Equal("Building release", session.Detail);

        source.Emit(Evt("s1", "PermissionRequest", cwd: @"D:\repos\isla", message: "Approve deploy", agent: "codex"));
        Assert.Equal("Approve deploy", session.Detail);

        source.Emit(Evt("s1", "Stop", cwd: @"D:\repos\isla", message: "All green", agent: "codex"));
        Assert.Equal(ClaudeSessionStatus.Done, session.Status);
        Assert.Equal("All green", session.Detail);
        Assert.Equal(1, session.CompletedCount);

        source.Emit(Evt("s1", "Stop", cwd: @"D:\repos\isla", message: "Deploy finished", agent: "codex"));
        Assert.Equal("Deploy finished", session.Detail);
        Assert.Equal(2, session.CompletedCount);
    }

    private static string CallerPath([CallerFilePath] string path = "") => path;
}
