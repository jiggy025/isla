using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Isla.Hook;

/// <summary>
/// Compacts Claude Code hook JSON into one single-line UTF-8 frame and sends
/// it over Isla's local named pipe with a short timeout so hooks never stall.
/// </summary>
public static class HookFraming
{
    public const string DefaultPipeName = "isla";
    public const int MaxStdinBytes = 256 * 1024;
    public const int MaxMessageChars = 200;

    /// <summary>
    /// Extracts the fields Isla cares about from Claude Code's raw hook JSON and
    /// formats them as one compact single-line JSON string. Returns null when
    /// the input is malformed or missing required fields.
    /// </summary>
    public static string? BuildPipeLine(string rawJson, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return null;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? sessionId = TryGetNonEmptyString(root, "session_id");
            string? hookEventName = TryGetNonEmptyString(root, "hook_event_name");
            if (sessionId is null || hookEventName is null)
            {
                return null;
            }

            string cwd = GetOptionalString(root, "cwd") ?? "";
            string? notificationType = GetOptionalString(root, "notification_type");
            string? toolName = GetOptionalString(root, "tool_name");
            string? message = NormalizeMessage(GetOptionalString(root, "message"));

            // Utf8JsonWriter with default options writes compact single-line JSON
            // and escapes control characters, keeping one event per pipe line.
            using var buffer = new MemoryStream();
            using var writer = new Utf8JsonWriter(buffer);

            writer.WriteStartObject();
            writer.WriteString("session_id", sessionId);
            writer.WriteString("cwd", cwd);
            writer.WriteString("hook_event_name", hookEventName);

            if (!string.IsNullOrEmpty(notificationType))
            {
                writer.WriteString("notification_type", notificationType);
            }

            if (!string.IsNullOrEmpty(toolName))
            {
                writer.WriteString("tool_name", toolName);
            }

            if (!string.IsNullOrEmpty(message))
            {
                writer.WriteString("message", message);
            }

            writer.WriteNumber("ts", now.ToUnixTimeMilliseconds());
            writer.WriteEndObject();
            writer.Flush();

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
    }

    /// <summary>
    /// Connects to the local named pipe with a short timeout and writes one
    /// newline-terminated UTF-8 line. Swallows expected pipe errors and returns
    /// false so Claude Code is never blocked if Isla isn't running.
    /// </summary>
    public static bool TrySendLine(string pipeName, string line, int timeoutMs = 150)
    {
        if (string.IsNullOrWhiteSpace(pipeName) || string.IsNullOrEmpty(line))
        {
            return false;
        }

        // Negative values mean infinite wait in NamedPipeClientStream.Connect.
        int effectiveTimeoutMs = Math.Max(0, timeoutMs);

        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.Out,
                PipeOptions.CurrentUserOnly);

            client.Connect(effectiveTimeoutMs);

            byte[] payload = Encoding.UTF8.GetBytes(line + "\n");
            client.Write(payload, 0, payload.Length);
            client.Flush();
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads UTF-8 text from a stream without buffering past <paramref name="maxBytes"/>
    /// in case a hook payload includes huge tool inputs.
    /// </summary>
    internal static string ReadBoundedUtf8(Stream input, int maxBytes = MaxStdinBytes)
    {
        if (maxBytes <= 0)
        {
            return "";
        }

        using var buffer = new MemoryStream();
        byte[] chunk = new byte[Math.Min(8192, maxBytes)];
        int totalRead = 0;

        while (totalRead < maxBytes)
        {
            int toRead = Math.Min(chunk.Length, maxBytes - totalRead);
            int read = input.Read(chunk, 0, toRead);
            if (read <= 0)
            {
                break;
            }

            buffer.Write(chunk, 0, read);
            totalRead += read;
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string? TryGetNonEmptyString(JsonElement root, string propertyName)
    {
        string? value = GetOptionalString(root, propertyName);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string? GetOptionalString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return prop.GetString();
    }

    private static string? NormalizeMessage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string singleLine = raw
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();

        if (singleLine.Length == 0)
        {
            return null;
        }

        if (singleLine.Length <= MaxMessageChars)
        {
            return singleLine;
        }

        int cut = MaxMessageChars;
        // Avoid splitting a UTF-16 surrogate pair at the truncation boundary.
        if (char.IsHighSurrogate(singleLine[cut - 1]))
        {
            cut--;
        }

        return singleLine[..cut];
    }
}
