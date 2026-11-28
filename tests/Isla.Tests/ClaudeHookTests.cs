using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Isla.Hook;

namespace Isla.Tests;

public sealed class ClaudeHookTests
{
    [Fact]
    public void BuildPipeLine_extracts_fields_and_flattens_multiline_message()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_764_300_000_123);
        var longMessage = "Approve command:\r\n" + new string('x', 290) + "\nend";
        var rawJson = JsonSerializer.Serialize(new
        {
            session_id = "sess-42",
            cwd = @"D:\Jiggy_Files\Isla",
            hook_event_name = "PermissionRequest",
            tool_name = "Bash",
            message = longMessage,
            tool_input = new { command = "dotnet test", large_blob = new string('z', 5000) }
        });

        var line = HookFraming.BuildPipeLine(rawJson, now);

        Assert.NotNull(line);
        Assert.DoesNotContain('\r', line);
        Assert.DoesNotContain('\n', line);

        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        Assert.Equal("sess-42", root.GetProperty("session_id").GetString());
        Assert.Equal(@"D:\Jiggy_Files\Isla", root.GetProperty("cwd").GetString());
        Assert.Equal("PermissionRequest", root.GetProperty("hook_event_name").GetString());
        Assert.Equal("Bash", root.GetProperty("tool_name").GetString());
        Assert.Equal(1_764_300_000_123, root.GetProperty("ts").GetInt64());
        Assert.False(root.TryGetProperty("tool_input", out _));

        var message = root.GetProperty("message").GetString();
        Assert.NotNull(message);
        Assert.True(message.Length <= HookFraming.MaxMessageChars);
        Assert.DoesNotContain('\r', message);
        Assert.DoesNotContain('\n', message);
        Assert.StartsWith("Approve command: xxx", message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{bad")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"session_id":"s1"}""")]
    [InlineData("""{"hook_event_name":"Stop"}""")]
    [InlineData("""{"session_id":"","hook_event_name":"Stop"}""")]
    [InlineData("""{"session_id":"s1","hook_event_name":"  "}""")]
    public void BuildPipeLine_returns_null_for_empty_invalid_or_incomplete_json(string rawJson)
    {
        var line = HookFraming.BuildPipeLine(rawJson, DateTimeOffset.UtcNow);

        Assert.Null(line);
    }

    [Fact]
    public void BuildPipeLine_preserves_notification_type_and_defaults_missing_cwd()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_764_300_001_000);
        var rawJson = """{"session_id":"s1","hook_event_name":"Notification","notification_type":"permission_prompt"}""";

        var line = HookFraming.BuildPipeLine(rawJson, now);

        Assert.NotNull(line);
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        Assert.Equal("s1", root.GetProperty("session_id").GetString());
        Assert.Equal("", root.GetProperty("cwd").GetString());
        Assert.Equal("Notification", root.GetProperty("hook_event_name").GetString());
        Assert.Equal("permission_prompt", root.GetProperty("notification_type").GetString());
        Assert.False(root.TryGetProperty("tool_name", out _));
        Assert.False(root.TryGetProperty("message", out _));
    }

    [Fact]
    public void TrySendLine_returns_false_quickly_when_no_server()
    {
        var sw = Stopwatch.StartNew();

        var sent = HookFraming.TrySendLine($"isla-missing-{Guid.NewGuid():N}", "{\"ok\":1}", timeoutMs: 100);

        sw.Stop();
        Assert.False(sent);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Expected < 1000 ms, took {sw.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task TrySendLine_delivers_line_with_newline_to_listening_pipe_server()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.In,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var readTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(cts.Token);
            using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
            return await reader.ReadLineAsync(cts.Token);
        }, cts.Token);

        var sent = await Task.Run(() => HookFraming.TrySendLine(pipeName, """{"session_id":"s1"}""", timeoutMs: 1000), cts.Token);
        var received = await readTask;

        Assert.True(sent);
        Assert.Equal("""{"session_id":"s1"}""", received);
    }

    [Fact]
    public void ReadBoundedUtf8_caps_input_at_max_bytes()
    {
        var oversized = new byte[HookFraming.MaxStdinBytes + 4096];
        Array.Fill(oversized, (byte)'a');
        using var stream = new MemoryStream(oversized);

        var text = HookFraming.ReadBoundedUtf8(stream, HookFraming.MaxStdinBytes);

        Assert.Equal(HookFraming.MaxStdinBytes, stream.Position);
        Assert.Equal(HookFraming.MaxStdinBytes, Encoding.UTF8.GetByteCount(text));
    }

    [Fact]
    public async Task Program_Run_sends_framed_stdin_to_custom_pipe_and_returns_zero()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.In,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var readTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(cts.Token);
            using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
            return await reader.ReadLineAsync(cts.Token);
        }, cts.Token);

        var inputBytes = Encoding.UTF8.GetBytes("""{"session_id":"s9","cwd":"C:\\repo","hook_event_name":"UserPromptSubmit"}""");
        using var stdin = new MemoryStream(inputBytes);

        var exitCode = await Task.Run(() => Program.Run(["--pipe", pipeName], stdin), cts.Token);
        var received = await readTask;

        Assert.Equal(0, exitCode);
        Assert.NotNull(received);
        using var doc = JsonDocument.Parse(received);
        Assert.Equal("s9", doc.RootElement.GetProperty("session_id").GetString());
        Assert.Equal("UserPromptSubmit", doc.RootElement.GetProperty("hook_event_name").GetString());
    }

    [Fact]
    public void Program_Run_returns_zero_even_when_pipe_is_missing_or_stream_throws()
    {
        using var emptyStdin = new MemoryStream();
        Assert.Equal(0, Program.Run(["--pipe", $"isla-missing-{Guid.NewGuid():N}", "--unknown-flag"], emptyStdin));

        using var failingStdin = new ThrowingStream();
        Assert.Equal(0, Program.Run(["--pipe", $"isla-missing-{Guid.NewGuid():N}"], failingStdin));
    }

    [Fact]
    public void ParsePipeName_defaults_to_isla_and_respects_pipe_flag()
    {
        Assert.Equal(HookFraming.DefaultPipeName, Program.ParsePipeName([]));
        Assert.Equal(HookFraming.DefaultPipeName, Program.ParsePipeName(["--pipe"]));
        Assert.Equal("custom-pipe", Program.ParsePipeName(["--pipe", "custom-pipe"]));
        Assert.Equal("eq-pipe", Program.ParsePipeName(["--pipe=eq-pipe"]));
    }

    [Fact]
    public void Program_RunMain_rejects_unknown_args_when_not_redirected_and_fails_open_when_redirected()
    {
        using var errBadArgs = new StringWriter();
        using var outBadArgs = new StringWriter();
        int badExit = Program.RunMain(
            ["--instll-hooks"],
            isInputRedirected: false,
            () => throw new InvalidOperationException("stdin should not be opened"),
            outBadArgs,
            errBadArgs);
        Assert.Equal(1, badExit);
        Assert.Contains("Usage:", errBadArgs.ToString());

        using var errEmpty = new StringWriter();
        using var outEmpty = new StringWriter();
        int emptyExit = Program.RunMain(
            [],
            isInputRedirected: false,
            () => throw new InvalidOperationException("stdin should not be opened"),
            outEmpty,
            errEmpty);
        Assert.Equal(0, emptyExit);
        Assert.Equal("", errEmpty.ToString());

        using var errHook = new StringWriter();
        using var outHook = new StringWriter();
        int hookExit = Program.RunMain(
            ["--unknown-flag"],
            isInputRedirected: true,
            () => new MemoryStream(),
            outHook,
            errHook);
        Assert.Equal(0, hookExit);
        Assert.Equal("", errHook.ToString());

        int throwingHookExit = Program.RunMain(
            ["--unknown-flag"],
            isInputRedirected: true,
            () => throw new IOException("stdin unavailable"),
            outHook,
            errHook);
        Assert.Equal(0, throwingHookExit);
    }

    [Fact]
    public void BuildPipeLine_includes_agent_field_defaulting_to_claude()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_764_300_002_000);
        var raw = """{"session_id":"s1","hook_event_name":"Stop"}""";

        var defaultLine = HookFraming.BuildPipeLine(raw, now);
        var customLine = HookFraming.BuildPipeLine(raw, now, agent: "cursor");

        Assert.NotNull(defaultLine);
        Assert.NotNull(customLine);

        using var defaultDoc = JsonDocument.Parse(defaultLine);
        Assert.Equal("claude", defaultDoc.RootElement.GetProperty("agent").GetString());

        using var customDoc = JsonDocument.Parse(customLine);
        Assert.Equal("cursor", customDoc.RootElement.GetProperty("agent").GetString());
    }

    [Fact]
    public void BuildAntigravityPipeLine_maps_camelCase_events_toolCall_and_error_stop()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_764_300_003_000);

        var preToolJson = """
            {
              "conversationId": "conv-123",
              "cwd": "D:\\Jiggy_Files\\Isla",
              "hookEventName": "PreToolUse",
              "toolCall": { "name": "run_command", "arguments": { "cmd": "dotnet test" } }
            }
            """;
        var preToolLine = HookFraming.BuildAntigravityPipeLine(preToolJson, now);
        Assert.NotNull(preToolLine);
        using (var doc = JsonDocument.Parse(preToolLine))
        {
            var root = doc.RootElement;
            Assert.Equal("antigravity", root.GetProperty("agent").GetString());
            Assert.Equal("conv-123", root.GetProperty("session_id").GetString());
            Assert.Equal(@"D:\Jiggy_Files\Isla", root.GetProperty("cwd").GetString());
            Assert.Equal("PreToolUse", root.GetProperty("hook_event_name").GetString());
            Assert.Equal("run_command", root.GetProperty("tool_name").GetString());
        }

        var preInvLine = HookFraming.BuildAntigravityPipeLine(
            """{"conversationId":"conv-123","cwd":"D:\\repo","hookEventName":"PreInvocation"}""",
            now);
        Assert.NotNull(preInvLine);
        using (var doc = JsonDocument.Parse(preInvLine))
        {
            Assert.Equal("UserPromptSubmit", doc.RootElement.GetProperty("hook_event_name").GetString());
            Assert.Equal("antigravity", doc.RootElement.GetProperty("agent").GetString());
        }

        var stopOkLine = HookFraming.BuildAntigravityPipeLine(
            """{"conversationId":"conv-123","cwd":"D:\\repo","hookEventName":"Stop","terminationReason":"NO_TOOL_CALL","fullyIdle":true}""",
            now);
        Assert.NotNull(stopOkLine);
        using (var doc = JsonDocument.Parse(stopOkLine))
        {
            Assert.Equal("Stop", doc.RootElement.GetProperty("hook_event_name").GetString());
        }

        var stopErrLine = HookFraming.BuildAntigravityPipeLine(
            """{"conversationId":"conv-123","cwd":"D:\\repo","hookEventName":"Stop","terminationReason":"ERROR","error":"Rate limit\nhit"}""",
            now);
        Assert.NotNull(stopErrLine);
        using (var doc = JsonDocument.Parse(stopErrLine))
        {
            Assert.Equal("StopFailure", doc.RootElement.GetProperty("hook_event_name").GetString());
            Assert.Equal("Rate limit hit", doc.RootElement.GetProperty("message").GetString());
        }

        var workspaceFallbackLine = HookFraming.BuildAntigravityPipeLine(
            """{"conversationId":"conv-456","workspacePaths":["D:\\Jiggy_Files\\Isla"],"hookEventName":"Stop","terminationReason":"ERROR","error":""}""",
            now);
        Assert.NotNull(workspaceFallbackLine);
        using (var doc = JsonDocument.Parse(workspaceFallbackLine))
        {
            Assert.Equal(@"D:\Jiggy_Files\Isla", doc.RootElement.GetProperty("cwd").GetString());
            Assert.Equal("StopFailure", doc.RootElement.GetProperty("hook_event_name").GetString());
            Assert.Equal("ERROR", doc.RootElement.GetProperty("message").GetString());
        }
    }

    [Theory]
    [InlineData("working", "UserPromptSubmit")]
    [InlineData("needs_you", "PermissionRequest")]
    [InlineData("done", "Stop")]
    [InlineData("error", "StopFailure")]
    public void BuildNotifyPipeLine_maps_statuses_and_defaults_session_id(string status, string expectedEvent)
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_764_300_004_000);
        var line = HookFraming.BuildNotifyPipeLine("Codex", status, sessionId: null, cwd: @"D:\repo", message: "All green", now);

        Assert.NotNull(line);
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        Assert.Equal("Codex", root.GetProperty("agent").GetString());
        Assert.Equal("default", root.GetProperty("session_id").GetString());
        Assert.Equal(@"D:\repo", root.GetProperty("cwd").GetString());
        Assert.Equal(expectedEvent, root.GetProperty("hook_event_name").GetString());
        Assert.Equal("All green", root.GetProperty("message").GetString());
    }

    [Fact]
    public void Run_antigravity_mode_writes_empty_json_object_and_exits_zero()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var missingPipe = $"isla-missing-{Guid.NewGuid():N}";
        var inputBytes = Encoding.UTF8.GetBytes("""{"conversationId":"c1","hookEventName":"Stop","terminationReason":"NO_TOOL_CALL"}""");

        int exit = Program.RunMain(
            ["--agent", "antigravity", "--pipe", missingPipe],
            isInputRedirected: true,
            () => new MemoryStream(inputBytes),
            stdout,
            stderr);

        Assert.Equal(0, exit);
        Assert.Equal("{}", stdout.ToString().Trim());
        Assert.Equal("", stderr.ToString());

        // Also when stdin throws or is not redirected, Antigravity must still get {} and exit 0.
        using var stdout2 = new StringWriter();
        using var stderr2 = new StringWriter();
        int exit2 = Program.RunMain(
            ["--agent=antigravity"],
            isInputRedirected: true,
            () => throw new IOException("broken"),
            stdout2,
            stderr2);

        Assert.Equal(0, exit2);
        Assert.Equal("{}", stdout2.ToString().Trim());
    }

    [Fact]
    public async Task RunMain_notify_sends_line_without_stdin_and_exits_zero()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.In,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var readTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(cts.Token);
            using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
            return await reader.ReadLineAsync(cts.Token);
        }, cts.Token);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await Task.Run(() => Program.RunMain(
            ["--notify", "--agent", "Codex", "--status", "done", "--message", "All green", "--pipe", pipeName],
            isInputRedirected: false,
            () => throw new InvalidOperationException("stdin should not be opened for --notify"),
            stdout,
            stderr), cts.Token);

        var received = await readTask;
        Assert.Equal(0, exit);
        Assert.Equal("", stderr.ToString());
        Assert.NotNull(received);

        using var doc = JsonDocument.Parse(received);
        Assert.Equal("Codex", doc.RootElement.GetProperty("agent").GetString());
        Assert.Equal("Stop", doc.RootElement.GetProperty("hook_event_name").GetString());
        Assert.Equal("All green", doc.RootElement.GetProperty("message").GetString());
    }

    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("stdin broken");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
