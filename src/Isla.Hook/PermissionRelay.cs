using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Isla.Hook;

/// <summary>
/// Two-way variant of the hook send for Claude <c>PermissionRequest</c> events: sends the
/// request to Isla, waits for the user's Approve/Deny, and prints Claude's decision JSON.
/// Every failure path prints nothing so Claude shows its normal prompt.
/// </summary>
public static class PermissionRelay
{
    public const string EntrypointVariable = "CLAUDE_CODE_ENTRYPOINT";
    public const string DesktopEntrypoint = "claude-desktop";
    public const int ConnectTimeoutMs = 150;
    public const int ReplyTimeoutMs = 300_000;
    private const int MaxReplyChars = 4096;

    /// <summary>
    /// Only Claude <c>PermissionRequest</c> events from Claude desktop sessions are relayed.
    /// Terminal sessions keep the fire-and-forget path because waiting could delay their prompt.
    /// </summary>
    public static bool ShouldRelay(string agent, string rawJson, Func<string, string?> getEnv)
    {
        if (!string.Equals(agent, HookFraming.DefaultAgent, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(getEnv(EntrypointVariable), DesktopEntrypoint, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("hook_event_name", out JsonElement name)
                && name.ValueKind == JsonValueKind.String
                && name.GetString() == "PermissionRequest";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static void Run(string rawJson, string pipeName, TextWriter stdout)
        => Run(rawJson, pipeName, stdout, IsTrustedServer, ReplyTimeoutMs);

    internal static void Run(
        string rawJson,
        string pipeName,
        TextWriter stdout,
        Func<PipeStream, bool> isTrustedServer,
        int replyTimeoutMs)
    {
        try
        {
            string requestId = Guid.NewGuid().ToString("N");
            string? line = HookFraming.BuildPermissionRequestLine(rawJson, DateTimeOffset.UtcNow, requestId);
            if (line is null)
            {
                return;
            }

            using var client = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
            client.Connect(ConnectTimeoutMs);

            // Never send the request (or believe a reply) unless the server is the real Isla.
            if (!isTrustedServer(client))
            {
                return;
            }

            byte[] payload = Encoding.UTF8.GetBytes(line + "\n");
            client.Write(payload, 0, payload.Length);
            client.Flush();

            string? reply = ReadReplyLine(client, replyTimeoutMs);
            string? json = ParseDecision(reply, requestId);
            if (json is not null)
            {
                stdout.WriteLine(json);
                stdout.Flush();
            }
        }
        catch
        {
            // Fail open: any error means "no decision" and Claude shows its normal prompt.
        }
    }

    private static string? ReadReplyLine(Stream stream, int timeoutMs)
    {
        // Asynchronous pipe handle, so the cancellation token really interrupts the wait.
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            return reader.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult() is { Length: <= MaxReplyChars } line
                ? line
                : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string? ParseDecision(string? reply, string requestId)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(reply);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("request_id", out JsonElement id)
                || id.ValueKind != JsonValueKind.String
                || id.GetString() != requestId
                || !root.TryGetProperty("decision", out JsonElement decision)
                || decision.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return PermissionDecisionJson.For(decision.GetString());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsTrustedServer(PipeStream pipe)
        => PeerCheck.IsTrustedIsla(
            GetServerExePath(pipe),
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Exe path of the process hosting the pipe, or null if it can't be determined.</summary>
    internal static string? GetServerExePath(PipeStream pipe)
    {
        try
        {
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid))
            {
                return null;
            }

            using Process process = Process.GetProcessById((int)pid);
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);
}
