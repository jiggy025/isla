using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Isla.Hook;
using Isla.Widgets.Claude;

namespace Isla.Tests;

public sealed class ClaudePipeServerTests : IDisposable
{
    private readonly string tempDir =
        Path.Combine(Path.GetTempPath(), "IslaClaudePipeTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TryParse_parses_hook_framing_output()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_764_300_000_123);
        var rawJson = JsonSerializer.Serialize(new
        {
            session_id = "sess-42",
            cwd = @"D:\Jiggy_Files\Isla",
            hook_event_name = "Notification",
            notification_type = "permission_prompt",
            tool_name = "Bash",
            message = "Approve\ncommand",
            tool_input = new { command = "dotnet test" }
        });

        var line = HookFraming.BuildPipeLine(rawJson, now);
        Assert.NotNull(line);

        var ok = ClaudeEventParser.TryParse(line, out var evt);

        Assert.True(ok);
        Assert.NotNull(evt);
        Assert.Equal("sess-42", evt.SessionId);
        Assert.Equal(@"D:\Jiggy_Files\Isla", evt.Cwd);
        Assert.Equal("Notification", evt.EventName);
        Assert.Equal("permission_prompt", evt.NotificationType);
        Assert.Equal("Bash", evt.ToolName);
        Assert.Equal("Approve command", evt.Message);
        Assert.Equal(now, evt.Timestamp);
        Assert.Equal("claude", evt.Agent);
    }

    [Fact]
    public void TryParse_reads_the_permission_description_into_the_pending_request()
    {
        Assert.True(ClaudeEventParser.TryParse(
            """{"session_id":"s1","hook_event_name":"PermissionRequest","tool_name":"PowerShell","request_id":"r1","summary":"New-Item x","summary_complete":true,"description":"Create an empty test folder"}""",
            out var evt));
        Assert.Equal("Create an empty test folder", evt!.Description);
        Assert.Equal("Create an empty test folder", new PendingPermission(evt, new MemoryStream(), null).Description);

        Assert.True(ClaudeEventParser.TryParse(
            """{"session_id":"s1","hook_event_name":"PermissionRequest","request_id":"r1","summary":"x"}""",
            out var without));
        Assert.Null(without!.Description);
    }

    [Fact]
    public void TryParse_reads_agent_field_and_defaults_to_claude_when_absent()
    {
        var okAntigravity = ClaudeEventParser.TryParse(
            """{"agent":"antigravity","session_id":"c1","hook_event_name":"Stop"}""",
            out var agEvt);

        Assert.True(okAntigravity);
        Assert.NotNull(agEvt);
        Assert.Equal("antigravity", agEvt.Agent);

        var okDefault = ClaudeEventParser.TryParse(
            """{"session_id":"s1","hook_event_name":"Stop"}""",
            out var claudeEvt);

        Assert.True(okDefault);
        Assert.NotNull(claudeEvt);
        Assert.Equal("claude", claudeEvt.Agent);
    }

    [Fact]
    public void TryParse_uses_utc_now_fallback_when_timestamp_is_absent()
    {
        var before = DateTimeOffset.UtcNow;
        var ok = ClaudeEventParser.TryParse("""{"session_id":"s1","hook_event_name":"Stop"}""", out var evt);
        var after = DateTimeOffset.UtcNow;

        Assert.True(ok);
        Assert.NotNull(evt);
        Assert.Equal("s1", evt.SessionId);
        Assert.Equal("", evt.Cwd);
        Assert.Equal("Stop", evt.EventName);
        Assert.Null(evt.NotificationType);
        Assert.Null(evt.ToolName);
        Assert.Null(evt.Message);
        Assert.InRange(evt.Timestamp, before.AddSeconds(-1), after.AddSeconds(1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{bad")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"session_id":"s1"}""")]
    [InlineData("""{"hook_event_name":"Stop"}""")]
    [InlineData("""{"session_id":"","hook_event_name":"Stop"}""")]
    [InlineData("""{"session_id":"  ","hook_event_name":"Stop"}""")]
    [InlineData("""{"session_id":"s1","hook_event_name":""}""")]
    [InlineData("""{"session_id":"s1","hook_event_name":"   "}""")]
    [InlineData("""{"session_id":123,"hook_event_name":"Stop"}""")]
    [InlineData("""{"session_id":"s1","hook_event_name":true}""")]
    public void TryParse_rejects_malformed_or_incomplete_lines(string? line)
    {
        var ok = ClaudeEventParser.TryParse(line!, out var evt);

        Assert.False(ok);
        Assert.Null(evt);
    }

    [Fact]
    public void TryParse_rejects_oversize_lines_and_accepts_exact_limit()
    {
        const string prefix = "{\"session_id\":\"s1\",\"hook_event_name\":\"Stop\",\"message\":\"";
        const string suffix = "\"}";
        int exactMsgLen = ClaudeEventParser.MaxLineBytes - Encoding.UTF8.GetByteCount(prefix) - Encoding.UTF8.GetByteCount(suffix);
        var exactLine = prefix + new string('a', exactMsgLen) + suffix;
        Assert.Equal(ClaudeEventParser.MaxLineBytes, Encoding.UTF8.GetByteCount(exactLine));
        Assert.True(ClaudeEventParser.TryParse(exactLine, out var exactEvt));
        Assert.NotNull(exactEvt);

        var overByOneAscii = prefix + new string('a', exactMsgLen + 1) + suffix;
        Assert.Equal(ClaudeEventParser.MaxLineBytes + 1, Encoding.UTF8.GetByteCount(overByOneAscii));
        Assert.False(ClaudeEventParser.TryParse(overByOneAscii, out var asciiEvt));
        Assert.Null(asciiEvt);

        // 25,000 CJK chars is < 64K UTF-16 chars, but 75,000+ UTF-8 bytes (> 64 KB).
        var overMultiByte = prefix + new string('中', 25_000) + suffix;
        Assert.True(overMultiByte.Length < ClaudeEventParser.MaxLineBytes);
        Assert.True(Encoding.UTF8.GetByteCount(overMultiByte) > ClaudeEventParser.MaxLineBytes);
        Assert.False(ClaudeEventParser.TryParse(overMultiByte, out var multiByteEvt));
        Assert.Null(multiByteEvt);
    }

    [Fact]
    public async Task PipeServer_receives_single_and_burst_events_from_hook_client()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        var log = new ErrorLog(tempDir);
        using var server = new ClaudePipeServer(pipeName, log);

        var received = new ConcurrentQueue<ClaudeHookEvent>();
        var singleArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var burstArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        server.EventReceived += (_, evt) =>
        {
            received.Enqueue(evt);
            if (evt.SessionId == "single-1")
            {
                singleArrived.TrySetResult();
            }

            if (received.Count >= 11)
            {
                burstArrived.TrySetResult();
            }
        };

        server.Start();

        var singleNow = DateTimeOffset.FromUnixTimeMilliseconds(1_764_300_010_000);
        var singleLine = HookFraming.BuildPipeLine(
            """{"session_id":"single-1","cwd":"C:\\work","hook_event_name":"UserPromptSubmit"}""",
            singleNow)!;

        Assert.True(HookFraming.TrySendLine(pipeName, singleLine, timeoutMs: 1000));
        await singleArrived.Task.WaitAsync(TimeSpan.FromSeconds(3));

        var expectedBurstIds = Enumerable.Range(0, 10).Select(i => $"burst-{i}").ToArray();
        var sendTasks = expectedBurstIds.Select(id => Task.Run(() =>
        {
            var line = HookFraming.BuildPipeLine(
                JsonSerializer.Serialize(new
                {
                    session_id = id,
                    cwd = @"D:\repo",
                    hook_event_name = "PreToolUse",
                    tool_name = "Read"
                }),
                DateTimeOffset.UtcNow)!;

            return HookFraming.TrySendLine(pipeName, line, timeoutMs: 1000);
        }));

        var sendResults = await Task.WhenAll(sendTasks);
        Assert.All(sendResults, Assert.True);

        await burstArrived.Task.WaitAsync(TimeSpan.FromSeconds(3));

        var allEvents = received.ToArray();
        Assert.Equal(11, allEvents.Length);
        foreach (var id in expectedBurstIds)
        {
            Assert.Contains(allEvents, e => e.SessionId == id && e.EventName == "PreToolUse" && e.ToolName == "Read");
        }
    }

    [Fact]
    public async Task PipeServer_ignores_garbage_line_and_keeps_listening()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        var log = new ErrorLog(tempDir);
        using var server = new ClaudePipeServer(pipeName, log);

        var received = new ConcurrentQueue<ClaudeHookEvent>();
        var twoValidArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        server.EventReceived += (_, evt) =>
        {
            received.Enqueue(evt);
            if (received.Count >= 2)
            {
                twoValidArrived.TrySetResult();
            }
        };

        server.Start();

        // Separate connection with garbage line, followed by valid line.
        Assert.True(HookFraming.TrySendLine(pipeName, "not json", timeoutMs: 1000));
        var firstValid = HookFraming.BuildPipeLine("""{"session_id":"valid-1","hook_event_name":"Stop"}""", DateTimeOffset.UtcNow)!;
        Assert.True(HookFraming.TrySendLine(pipeName, firstValid, timeoutMs: 1000));

        // Single connection with garbage line + valid line.
        using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly))
        {
            await client.ConnectAsync(1000);
            var secondValid = HookFraming.BuildPipeLine("""{"session_id":"valid-2","hook_event_name":"Notification","message":"Done"}""", DateTimeOffset.UtcNow)!;
            var payload = Encoding.UTF8.GetBytes("still not json\n" + secondValid + "\n");
            await client.WriteAsync(payload);
            await client.FlushAsync();
        }

        await twoValidArrived.Task.WaitAsync(TimeSpan.FromSeconds(3));

        var events = received.ToArray();
        Assert.Equal(2, events.Length);
        Assert.Contains(events, e => e.SessionId == "valid-1");
        Assert.Contains(events, e => e.SessionId == "valid-2" && e.Message == "Done");

        server.Dispose();
        server.Dispose(); // idempotent
        Assert.False(File.Exists(Path.Combine(tempDir, "error.log")));
    }

    [Fact]
    public async Task PipeServer_drops_oversize_stream_and_disposes_promptly_with_stalled_client()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        var log = new ErrorLog(tempDir);
        using var server = new ClaudePipeServer(pipeName, log);

        var validArrived = new TaskCompletionSource<ClaudeHookEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.EventReceived += (_, evt) => validArrived.TrySetResult(evt);
        server.Start();

        // Send > 64 KB without a newline; server must reject without OOM and keep listening.
        using (var oversizeClient = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly))
        {
            await oversizeClient.ConnectAsync(1000);
            var oversized = new byte[ClaudeEventParser.MaxLineBytes + 2048];
            Array.Fill(oversized, (byte)'x');
            try
            {
                await oversizeClient.WriteAsync(oversized);
                await oversizeClient.FlushAsync();
            }
            catch (IOException)
            {
                // Expected if server closes the pipe as soon as the limit is exceeded.
            }
        }

        var validLine = HookFraming.BuildPipeLine("""{"session_id":"after-oversize","hook_event_name":"Stop"}""", DateTimeOffset.UtcNow)!;
        Assert.True(HookFraming.TrySendLine(pipeName, validLine, timeoutMs: 1000));
        var evt = await validArrived.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("after-oversize", evt.SessionId);

        // Hold a stalled partial connection open, then verify Dispose() does not wait for the 1 s read timeout.
        using var stalledClient = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        await stalledClient.ConnectAsync(1000);
        await stalledClient.WriteAsync(Encoding.UTF8.GetBytes("""{"session_id":"stalled"""));
        await stalledClient.FlushAsync();

        var sw = Stopwatch.StartNew();
        server.Dispose();
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 800, $"Expected fast Dispose(), took {sw.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task PipeServer_posts_events_to_synchronization_context()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        var log = new ErrorLog(tempDir);
        var syncContext = new RecordingSynchronizationContext();
        using var server = new ClaudePipeServer(pipeName, log, syncContext);

        var arrived = new TaskCompletionSource<ClaudeHookEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.EventReceived += (_, evt) => arrived.TrySetResult(evt);
        server.Start();

        var line = HookFraming.BuildPipeLine("""{"session_id":"ui-1","hook_event_name":"Stop"}""", DateTimeOffset.UtcNow)!;
        Assert.True(HookFraming.TrySendLine(pipeName, line, timeoutMs: 1000));

        var evt = await arrived.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("ui-1", evt.SessionId);
        Assert.True(syncContext.PostCount >= 1);
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        private int postCount;
        public int PostCount => Volatile.Read(ref postCount);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref postCount);
            ThreadPool.QueueUserWorkItem(_ => d(state));
        }
    }
}
