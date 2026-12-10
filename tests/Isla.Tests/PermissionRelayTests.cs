using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Isla.Hook;

namespace Isla.Tests;

public sealed class PermissionRelayTests
{
    private const string DesktopEnv = "claude-desktop";

    private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    [Fact]
    public void Describe_bash_returns_the_command()
    {
        var input = Json("""{"command":"dotnet test --no-build"}""");
        Assert.Equal("dotnet test --no-build", ToolSummary.Describe("Bash", input));
    }

    [Fact]
    public void Describe_powershell_returns_the_command()
    {
        var input = Json("""{"command":"Get-ChildItem","description":"List files"}""");
        Assert.Equal("Get-ChildItem", ToolSummary.Describe("PowerShell", input));
    }

    [Fact]
    public void Describe_file_tools_return_the_file_path()
    {
        var input = Json("""{"file_path":"D:\\a\\b.cs","old_string":"x","new_string":"y"}""");
        Assert.Equal(@"D:\a\b.cs", ToolSummary.Describe("Edit", input));
        Assert.Equal(@"D:\a\b.cs", ToolSummary.Describe("Write", input));
        Assert.Equal(@"D:\a\b.cs", ToolSummary.Describe("Read", input));
    }

    [Fact]
    public void Describe_other_tools_return_compact_key_value_pairs()
    {
        var input = Json("""{"query":"isla","limit":5,"opts":{"a":1}}""");
        Assert.Equal("""query="isla" limit=5 opts={"a":1}""", ToolSummary.Describe("mcp__x__search", input));
    }

    [Fact]
    public void Describe_null_input_returns_the_tool_name()
    {
        Assert.Equal("Bash", ToolSummary.Describe("Bash", null));
    }

    [Fact]
    public void Request_frame_carries_claudes_description_capped_at_200_chars()
    {
        const string raw = """{"session_id":"s1","hook_event_name":"PermissionRequest","cwd":"D:\\x","tool_name":"PowerShell","tool_input":{"command":"New-Item x","description":"Create an empty test folder"}}""";
        var frame = Json(HookFraming.BuildPermissionRequestLine(raw, DateTimeOffset.UnixEpoch, "r1")!);
        Assert.Equal("Create an empty test folder", frame.GetProperty("description").GetString());
        Assert.Equal("New-Item x", frame.GetProperty("summary").GetString()); // the command still travels whole

        var longRaw = raw.Replace("Create an empty test folder", new string('d', 500));
        var longFrame = Json(HookFraming.BuildPermissionRequestLine(longRaw, DateTimeOffset.UnixEpoch, "r1")!);
        Assert.Equal(200, longFrame.GetProperty("description").GetString()!.Length);

        var noDescription = raw.Replace(",\"description\":\"Create an empty test folder\"", "");
        Assert.False(Json(HookFraming.BuildPermissionRequestLine(noDescription, DateTimeOffset.UnixEpoch, "r1")!)
            .TryGetProperty("description", out _));
    }

    [Fact]
    public void Decision_json_allow_and_deny_match_spec_and_unknown_is_null()
    {
        Assert.Equal(
            """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}""",
            PermissionDecisionJson.For("allow"));
        Assert.Equal(
            """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"Denied from Isla"}}}""",
            PermissionDecisionJson.For("deny"));
        Assert.Null(PermissionDecisionJson.For("none"));
        Assert.Null(PermissionDecisionJson.For(""));
        Assert.Null(PermissionDecisionJson.For("ALLOW "));
    }

    [Fact]
    public void Peer_check_accepts_only_installed_isla_paths()
    {
        const string hookDir = @"C:\Tools\Isla";
        const string local = @"C:\Users\me\AppData\Local";

        Assert.True(PeerCheck.IsTrustedIsla(@"C:\Tools\Isla\Isla.exe", hookDir, local));
        Assert.True(PeerCheck.IsTrustedIsla(@"c:\tools\isla\ISLA.EXE", hookDir, local));
        Assert.True(PeerCheck.IsTrustedIsla(@"C:\Users\me\AppData\Local\Isla\app-1.2\Isla.exe", hookDir, local));

        Assert.False(PeerCheck.IsTrustedIsla(null, hookDir, local));
        Assert.False(PeerCheck.IsTrustedIsla("", hookDir, local));
        Assert.False(PeerCheck.IsTrustedIsla(@"C:\Tools\Isla\Other.exe", hookDir, local));
        Assert.False(PeerCheck.IsTrustedIsla(@"C:\Temp\Isla.exe", hookDir, local));
        Assert.False(PeerCheck.IsTrustedIsla(@"C:\Users\me\AppData\Local\IslaEvil\Isla.exe", hookDir, local));
        Assert.False(PeerCheck.IsTrustedIsla(@"C:\Users\me\AppData\Local\Isla\..\Evil\Isla.exe", hookDir, local));
    }

    // Starts a fake Isla: accepts one connection, captures the request line, then lets
    // the caller's handler reply (or just close).
    private static Task<string?> StartServer(string pipeName, Func<string, string?> replyFor)
    {
        var server = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        return Task.Run(async () =>
        {
            using (server)
            {
                try
                {
                    await server.WaitForConnectionAsync();
                }
                catch (IOException)
                {
                    // The client connected and hung up before we started waiting (untrusted-peer case).
                    return null;
                }

                using var reader = new StreamReader(server, new UTF8Encoding(false), false, 1024, leaveOpen: true);
                string? request = await reader.ReadLineAsync();
                string? reply = request is null ? null : replyFor(request);
                if (reply is not null)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(reply + "\n");
                    await server.WriteAsync(bytes);
                    await server.FlushAsync();
                    // Let the client read before the pipe goes away.
                    await Task.Delay(100);
                }
                return request;
            }
        });
    }

    private static string RawPermissionRequest(string command = "dotnet test") =>
        JsonSerializer.Serialize(new
        {
            session_id = "s1",
            cwd = @"D:\proj",
            hook_event_name = "PermissionRequest",
            tool_name = "Bash",
            tool_input = new { command }
        });

    private static string? EnvDesktop(string name) => name == "CLAUDE_CODE_ENTRYPOINT" ? DesktopEnv : null;

    private static string RunRelay(
        string pipeName,
        Func<System.IO.Pipes.PipeStream, bool>? peerOk = null,
        string raw = "",
        int replyTimeoutMs = 5000)
    {
        var stdout = new StringWriter();
        PermissionRelay.Run(
            string.IsNullOrEmpty(raw) ? RawPermissionRequest() : raw,
            pipeName,
            stdout,
            peerOk ?? (_ => true),
            replyTimeoutMs);
        return stdout.ToString();
    }

    private static string IdOf(string request)
    {
        using var doc = JsonDocument.Parse(request);
        return doc.RootElement.GetProperty("request_id").GetString()!;
    }

    [Fact]
    public async Task Relay_prints_allow_when_isla_replies_allow()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        var server = StartServer(pipe, req => $$"""{"request_id":"{{IdOf(req)}}","decision":"allow"}""");

        string output = RunRelay(pipe);

        string? request = await server;
        Assert.Equal(PermissionDecisionJson.For("allow"), output.Trim());

        using var doc = JsonDocument.Parse(request!);
        var root = doc.RootElement;
        Assert.Equal("PermissionRequest", root.GetProperty("hook_event_name").GetString());
        Assert.Equal("claude", root.GetProperty("agent").GetString());
        Assert.Equal("dotnet test", root.GetProperty("summary").GetString());
        Assert.True(root.GetProperty("summary_complete").GetBoolean());
        Assert.Equal(32, root.GetProperty("request_id").GetString()!.Length);
    }

    [Fact]
    public async Task Relay_prints_deny_when_isla_replies_deny()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        var server = StartServer(pipe, req => $$"""{"request_id":"{{IdOf(req)}}","decision":"deny"}""");

        string output = RunRelay(pipe);

        await server;
        Assert.Equal(PermissionDecisionJson.For("deny"), output.Trim());
    }

    [Fact]
    public void Relay_prints_nothing_when_no_server()
    {
        Assert.Equal("", RunRelay($"isla-relay-missing-{Guid.NewGuid():N}"));
    }

    [Fact]
    public async Task Relay_prints_nothing_when_request_id_does_not_match()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        var server = StartServer(pipe, _ => """{"request_id":"not-the-id","decision":"allow"}""");

        string output = RunRelay(pipe);

        await server;
        Assert.Equal("", output);
    }

    [Fact]
    public async Task Relay_prints_nothing_when_isla_replies_none()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        var server = StartServer(pipe, req => $$"""{"request_id":"{{IdOf(req)}}","decision":"none"}""");

        string output = RunRelay(pipe);

        await server;
        Assert.Equal("", output);
    }

    [Fact]
    public async Task Relay_prints_nothing_when_server_closes_without_reply()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        var server = StartServer(pipe, _ => null);

        string output = RunRelay(pipe);

        await server;
        Assert.Equal("", output);
    }

    [Fact]
    public async Task Relay_prints_nothing_and_sends_nothing_when_peer_is_not_trusted()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        bool sawRequest = false;
        var server = StartServer(pipe, req =>
        {
            sawRequest = true;
            return $$"""{"request_id":"{{IdOf(req)}}","decision":"allow"}""";
        });

        string output = RunRelay(pipe, peerOk: _ => false);

        // Hook disconnected without sending, so the fake server reads EOF.
        string? request = await server;
        Assert.Equal("", output);
        Assert.Null(request);
        Assert.False(sawRequest);
    }

    [Fact]
    public async Task Relay_prints_nothing_when_nobody_replies_before_the_timeout()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        var server = StartServer(pipe, _ => { Thread.Sleep(1500); return null; });

        string output = RunRelay(pipe, replyTimeoutMs: 200);

        await server;
        Assert.Equal("", output);
    }

    [Fact]
    public async Task Relay_marks_summary_incomplete_and_stays_under_the_frame_limit_for_huge_commands()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        var server = StartServer(pipe, _ => null);

        string raw = RawPermissionRequest(new string('x', 100_000));
        RunRelay(pipe, raw: raw);

        string? request = await server;
        Assert.NotNull(request);
        Assert.True(Encoding.UTF8.GetByteCount(request!) <= HookFraming.MaxFrameBytes);
        using var doc = JsonDocument.Parse(request!);
        Assert.False(doc.RootElement.GetProperty("summary_complete").GetBoolean());
        Assert.Contains("open Claude to see all", doc.RootElement.GetProperty("summary").GetString());
    }

    [Theory]
    [InlineData("claude-desktop", "claude", "PermissionRequest", true)]
    [InlineData("cli", "claude", "PermissionRequest", false)]
    [InlineData(null, "claude", "PermissionRequest", false)]
    [InlineData("claude-desktop", "antigravity", "PermissionRequest", false)]
    [InlineData("claude-desktop", "claude", "PreToolUse", false)]
    public void ShouldRelay_only_for_claude_desktop_permission_requests(
        string? entrypoint, string agent, string eventName, bool expected)
    {
        string raw = JsonSerializer.Serialize(new { session_id = "s", hook_event_name = eventName });
        string? Env(string n) => n == "CLAUDE_CODE_ENTRYPOINT" ? entrypoint : null;

        Assert.Equal(expected, PermissionRelay.ShouldRelay(agent, raw, Env));
    }

    [Fact]
    public async Task Program_Run_relays_permission_requests_in_desktop_sessions_only()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        var server = StartServer(pipe, req => $$"""{"request_id":"{{IdOf(req)}}","decision":"allow"}""");
        var stdout = new StringWriter();
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(RawPermissionRequest()));

        // The default peer check rejects this test process (not Isla.exe), so nothing is printed,
        // proving the relay path ran without trusting an untrusted server.
        int exit = Program.Run(["--pipe", pipe], stdin, stdout, EnvDesktop);

        await server;
        Assert.Equal(0, exit);
        Assert.Equal("", stdout.ToString());
    }

    [Fact]
    public async Task Server_exe_path_resolves_to_the_process_hosting_the_pipe()
    {
        string pipe = $"isla-relay-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task connected = server.WaitForConnectionAsync();
        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        client.Connect(1000);
        await connected;

        Assert.Equal(
            Environment.ProcessPath, PermissionRelay.GetServerExePath(client), ignoreCase: true);
    }
}
