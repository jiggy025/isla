using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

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

    /// <returns>
    /// False only when Isla could not be reached at all (no pipe within the connect timeout),
    /// so the caller can fall back to the one-way send and the session still shows "needs you".
    /// True once connected, even to an untrusted server: never send anything to that pipe.
    /// </returns>
    public static bool Run(string rawJson, string pipeName, TextWriter stdout)
        => Run(rawJson, pipeName, stdout, IsTrustedServer, ReplyTimeoutMs);

    internal static bool Run(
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
                return false;
            }

            using var client = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
            try
            {
                client.Connect(ConnectTimeoutMs);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                return false; // Isla not listening (not running, or busy for 150 ms)
            }

            // Never send the request (or believe a reply) unless the server is the real Isla.
            if (!isTrustedServer(client))
            {
                return true;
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

            return true;
        }
        catch
        {
            // Fail open: any error means "no decision" and Claude shows its normal prompt.
            return true;
        }
    }

    private static string? ReadReplyLine(Stream stream, int timeoutMs)
    {
        // Asynchronous pipe handle, so the cancellation token really interrupts the wait.
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            // Read byte by byte up to the newline, and stop as soon as the reply is longer than
            // any real answer: a broken or hostile server can't make the hook buffer an endless line.
            // (Isla's reply is ASCII JSON under 200 bytes, so bytes == chars here.)
            var bytes = new List<byte>(256);
            var one = new byte[1];
            while (true)
            {
                int read = stream.ReadAsync(one, cts.Token).AsTask().GetAwaiter().GetResult();
                if (read == 0)
                {
                    return null; // closed before a full line
                }

                if (one[0] == (byte)'\n')
                {
                    return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
                }

                if (bytes.Count >= MaxReplyChars)
                {
                    return null;
                }

                bytes.Add(one[0]);
            }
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

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    /// <summary>
    /// Exe path of the process hosting the pipe, or null if it can't be determined.
    /// Uses <c>QueryFullProcessImageName</c> with a limited-rights handle because
    /// <c>Process.MainModule</c> fails when Isla is elevated and the hook is not.
    /// </summary>
    internal static string? GetServerExePath(PipeStream pipe)
    {
        try
        {
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid))
            {
                return null;
            }

            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var buffer = new StringBuilder(1024);
                uint size = (uint)buffer.Capacity;
                if (!QueryFullProcessImageName(process, 0, buffer, ref size))
                {
                    return null;
                }

                return buffer.ToString();
            }
            finally
            {
                CloseHandle(process);
            }
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(
        SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(
        uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
