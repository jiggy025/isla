using System.IO.Pipes;
using System.Text;
using Isla.Widgets.Claude;

namespace Isla.Tests;

public sealed class ClaudePipeServerPermissionTests : IDisposable
{
    private readonly string tempDir =
        Path.Combine(Path.GetTempPath(), "IslaPermissionPipeTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private const string RequestFrame =
        """{"agent":"claude","session_id":"s1","cwd":"C:/work","hook_event_name":"PermissionRequest","tool_name":"Bash","ts":1764300000000,"request_id":"abc123","summary":"Run: dotnet test","summary_complete":true}""";

    private static NamedPipeClientStream Connect(string pipeName)
    {
        var client = new NamedPipeClientStream(
            ".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        client.Connect(5000);
        return client;
    }

    private static async Task SendLine(Stream stream, string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
    }

    private static async Task<string> ReadLine(Stream stream)
    {
        var buf = new byte[1024];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sb = new StringBuilder();
        while (!sb.ToString().Contains('\n'))
        {
            int n = await stream.ReadAsync(buf, cts.Token);
            if (n == 0)
            {
                break;
            }

            sb.Append(Encoding.UTF8.GetString(buf, 0, n));
        }

        return sb.ToString();
    }

    private ClaudePipeServer Make(string pipeName, bool trusted) =>
        new(pipeName, new ErrorLog(tempDir), isTrustedClient: _ => trusted);

    [Fact]
    public async Task Request_from_trusted_client_raises_PermissionRequested_and_reply_reaches_client()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = Make(pipeName, trusted: true);
        var requested = new TaskCompletionSource<PendingPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        var plain = new TaskCompletionSource<ClaudeHookEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PermissionRequested += (_, p) => requested.TrySetResult(p);
        server.EventReceived += (_, e) => plain.TrySetResult(e);
        server.Start();

        using var client = Connect(pipeName);
        await SendLine(client, RequestFrame);

        // Longer than the 1 s read timeout: the connection must stay open while the user decides.
        var pending = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(1500);

        Assert.Equal("abc123", pending.RequestId);
        Assert.Equal("s1", pending.SessionId);
        Assert.Equal("Bash", pending.ToolName);
        Assert.Equal("Run: dotnet test", pending.Summary);
        Assert.Equal("C:/work", pending.Cwd);
        Assert.True(pending.SummaryComplete);
        Assert.Equal("PermissionRequest", (await plain.Task.WaitAsync(TimeSpan.FromSeconds(5))).EventName);

        Assert.True(pending.TrySend("allow"));
        Assert.Equal("""{"request_id":"abc123","decision":"allow"}""" + "\n", await ReadLine(client));
    }

    [Fact]
    public async Task Second_TrySend_is_ignored()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = Make(pipeName, trusted: true);
        var requested = new TaskCompletionSource<PendingPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PermissionRequested += (_, p) => requested.TrySetResult(p);
        server.Start();

        using var client = Connect(pipeName);
        await SendLine(client, RequestFrame);
        var pending = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(pending.TrySend("deny"));
        Assert.False(pending.TrySend("allow"));
        Assert.Equal("""{"request_id":"abc123","decision":"deny"}""" + "\n", await ReadLine(client));
    }

    [Fact]
    public async Task Client_disconnect_fires_Closed()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = Make(pipeName, trusted: true);
        var requested = new TaskCompletionSource<PendingPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PermissionRequested += (_, p) => requested.TrySetResult(p);
        server.Start();

        var client = Connect(pipeName);
        await SendLine(client, RequestFrame);
        var pending = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        int closedCount = 0;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Closed += (_, _) =>
        {
            Interlocked.Increment(ref closedCount);
            closed.TrySetResult();
        };

        client.Dispose();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(200);

        Assert.Equal(1, closedCount);
        Assert.False(pending.TrySend("allow"));
    }

    [Fact]
    public async Task Untrusted_client_request_is_a_plain_event()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = Make(pipeName, trusted: false);
        int requests = 0;
        var plain = new TaskCompletionSource<ClaudeHookEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PermissionRequested += (_, _) => Interlocked.Increment(ref requests);
        server.EventReceived += (_, e) => plain.TrySetResult(e);
        server.Start();

        using var client = Connect(pipeName);
        await SendLine(client, RequestFrame);

        var evt = await plain.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("PermissionRequest", evt.EventName);
        await Task.Delay(300);
        Assert.Equal(0, requests);

        // The connection is closed normally: the client sees end-of-stream (empty read).
        Assert.Equal("", await ReadLine(client));
    }

    [Fact]
    public async Task Request_id_within_limit_is_relayed_and_exceeding_max_length_is_treated_as_plain_event()
    {
        // Exact limit (128 chars) is still relayed with PendingPermission.
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = Make(pipeName, trusted: true);
        var requested = new TaskCompletionSource<PendingPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        var plain = new TaskCompletionSource<ClaudeHookEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requestCount = 0;
        server.PermissionRequested += (_, p) =>
        {
            Interlocked.Increment(ref requestCount);
            requested.TrySetResult(p);
        };
        server.EventReceived += (_, e) =>
        {
            if (e.RequestId?.Length > 128)
            {
                plain.TrySetResult(e);
            }
        };
        server.Start();

        var maxId = new string('a', 128);
        var validFrame =
            $$"""{"agent":"claude","session_id":"s1","cwd":"C:/work","hook_event_name":"PermissionRequest","tool_name":"Bash","ts":1764300000000,"request_id":"{{maxId}}","summary":"ls","summary_complete":true}""";

        using var validClient = Connect(pipeName);
        await SendLine(validClient, validFrame);
        var pending = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(maxId, pending.RequestId);
        Assert.True(pending.TrySend("allow"));
        Assert.Equal($$"""{"request_id":"{{maxId}}","decision":"allow"}""" + "\n", await ReadLine(validClient));

        // 129 chars exceeds the limit -> treated as plain event, no PendingPermission, connection closes.
        var longId = new string('x', 129);
        var oversizeFrame =
            $$"""{"agent":"claude","session_id":"s2","cwd":"C:/work","hook_event_name":"PermissionRequest","tool_name":"Bash","ts":1764300000000,"request_id":"{{longId}}","summary":"ls","summary_complete":true}""";

        using var oversizeClient = Connect(pipeName);
        await SendLine(oversizeClient, oversizeFrame);

        var evt = await plain.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("PermissionRequest", evt.EventName);
        Assert.Equal("s2", evt.SessionId);
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref requestCount));
        Assert.Equal("", await ReadLine(oversizeClient));
    }

    [Fact]
    public async Task Dispose_during_hold_fires_Closed_and_client_sees_eof()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        using var server = Make(pipeName, trusted: true);
        var requested = new TaskCompletionSource<PendingPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PermissionRequested += (_, p) => requested.TrySetResult(p);
        server.Start();

        using var client = Connect(pipeName);
        await SendLine(client, RequestFrame);
        var pending = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        int closedCount = 0;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Closed += (_, _) =>
        {
            Interlocked.Increment(ref closedCount);
            closed.TrySetResult();
        };

        server.Dispose();

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        Assert.Equal(1, closedCount);
        Assert.True(pending.IsClosed);
        Assert.False(pending.TrySend("allow"));
        Assert.Equal("", await ReadLine(client));
    }

    [Fact]
    public async Task PermissionRequested_and_Closed_marshal_to_synchronization_context()
    {
        var pipeName = $"isla-test-{Guid.NewGuid():N}";
        var syncContext = new RecordingSynchronizationContext();
        using var server = new ClaudePipeServer(pipeName, new ErrorLog(tempDir), syncContext, _ => true);
        var requested = new TaskCompletionSource<(PendingPermission Pending, bool OnSyncContext)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        server.PermissionRequested += (_, p) => requested.TrySetResult((p, syncContext.IsCurrent));
        server.Start();

        var client = Connect(pipeName);
        await SendLine(client, RequestFrame);

        var (pending, requestedOnContext) = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(requestedOnContext);

        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Closed += (_, _) => closed.TrySetResult(syncContext.IsCurrent);

        client.Dispose();
        bool closedOnContext = await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(closedOnContext);
        Assert.True(syncContext.PostCount >= 3);
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        private readonly ThreadLocal<bool> onContext = new();
        private int postCount;

        public int PostCount => Volatile.Read(ref postCount);
        public bool IsCurrent => onContext.Value;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref postCount);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                onContext.Value = true;
                try
                {
                    d(state);
                }
                finally
                {
                    onContext.Value = false;
                }
            });
        }
    }
}
