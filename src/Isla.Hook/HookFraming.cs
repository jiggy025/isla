using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Isla.Hook;

/// <summary>
/// Compacts AI hook JSON (Claude Code, Antigravity, or generic <c>--notify</c> calls)
/// into one single-line UTF-8 frame and sends it over Isla's local named pipe with
/// a short timeout so hooks never stall.
/// </summary>
public static class HookFraming
{
    public const string DefaultPipeName = "isla";
    public const string DefaultAgent = "claude";
    public const string AntigravityAgent = "antigravity";
    public const string RateLimitsUpdatedEventName = "RateLimitsUpdated";
    public const int MaxStdinBytes = 256 * 1024;
    public const int MaxMessageChars = 200;

    /// <summary>Mirrors Isla's <c>ClaudeEventParser.MaxLineBytes</c>: longer lines are dropped.</summary>
    public const int MaxFrameBytes = 64 * 1024;

    /// <summary>Longest description (Claude's own label for a command) sent to Isla.</summary>
    public const int MaxDescriptionChars = 200;

    internal const string SummaryTruncatedNote = "… open Claude to see all";

    /// <summary>
    /// Extracts the fields Isla cares about from Claude Code's raw hook JSON and
    /// formats them as one compact single-line JSON string. Returns null when
    /// the input is malformed or missing required fields.
    /// </summary>
    public static string? BuildPipeLine(string rawJson, DateTimeOffset now, string agent = DefaultAgent)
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

            string effectiveAgent = string.IsNullOrWhiteSpace(agent) ? DefaultAgent : agent.Trim();
            string cwd = GetOptionalString(root, "cwd") ?? "";
            string? notificationType = GetOptionalString(root, "notification_type");
            string? toolName = GetOptionalString(root, "tool_name");
            string? message = NormalizeMessage(GetOptionalString(root, "message"));

            return WritePipeLine(effectiveAgent, sessionId, cwd, hookEventName, notificationType, toolName, message, now);
        }
    }

    /// <summary>
    /// Builds the <c>PermissionRequest</c> frame for the two-way relay: today's frame plus
    /// <c>request_id</c>, a display <c>summary</c> of <c>tool_input</c>, and
    /// <c>summary_complete</c> (false when the summary was cut to fit
    /// <see cref="MaxFrameBytes"/>, so Isla must not offer Approve).
    /// </summary>
    internal static string? BuildPermissionRequestLine(string rawJson, DateTimeOffset now, string requestId)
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
            string? toolName = GetOptionalString(root, "tool_name");
            JsonElement? toolInput = root.TryGetProperty("tool_input", out JsonElement ti) ? ti : null;
            string summary = ToolSummary.Describe(toolName, toolInput);
            string? message = NormalizeMessage(GetOptionalString(root, "message"));

            // Claude's own plain-language label for the command ("Create an empty test folder"),
            // shown first on the island. Display text only: capped, and never the approval basis
            // on its own (the full command still travels in "summary").
            string? description = toolInput is { ValueKind: JsonValueKind.Object } input
                ? GetOptionalString(input, "description")?.Trim()
                : null;
            if (description is { Length: > MaxDescriptionChars })
            {
                description = description[..MaxDescriptionChars];
            }

            string Build(string s, bool complete) => WritePipeLine(
                DefaultAgent, sessionId, cwd, hookEventName, GetOptionalString(root, "notification_type"),
                toolName, message, now, requestId, s, complete, description);

            string line = Build(summary, true);
            if (Encoding.UTF8.GetByteCount(line) < MaxFrameBytes)
            {
                return line;
            }

            // Too big: keep as much of the summary as fits (JSON escaping can inflate it, so
            // shrink until the frame fits) and mark it incomplete.
            int keep = Math.Min(summary.Length, MaxFrameBytes);
            while (keep > 0)
            {
                keep = (int)(keep * 0.9);
                if (keep > 0 && char.IsHighSurrogate(summary[keep - 1]))
                {
                    keep--;
                }

                line = Build(summary[..keep] + SummaryTruncatedNote, false);
                if (Encoding.UTF8.GetByteCount(line) < MaxFrameBytes)
                {
                    return line;
                }
            }

            return Build(SummaryTruncatedNote, false);
        }
    }

    /// <summary>
    /// Translates Antigravity's camelCase hook payload (<c>conversationId</c>,
    /// <c>hookEventName</c>, <c>toolCall.name</c>, <c>terminationReason</c>) into
    /// Isla's normalized single-line pipe frame tagged with <c>"agent":"antigravity"</c>.
    /// </summary>
    public static string? BuildAntigravityPipeLine(string rawJson, DateTimeOffset now)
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

            string? sessionId = TryGetNonEmptyString(root, "conversationId")
                ?? TryGetNonEmptyString(root, "session_id");
            string? rawEvent = TryGetNonEmptyString(root, "hookEventName");
            if (sessionId is null || rawEvent is null)
            {
                return null;
            }

            string cwd = TryGetNonEmptyString(root, "cwd") ?? TryGetFirstWorkspacePath(root) ?? "";
            string? toolName = TryGetToolCallName(root);
            string? terminationReason = TryGetNonEmptyString(root, "terminationReason");
            string? error = TryGetNonEmptyString(root, "error");
            string? rawMessage = TryGetNonEmptyString(root, "message");

            string mappedEvent;
            string? message;

            switch (rawEvent)
            {
                case "SessionStart":
                    mappedEvent = "SessionStart";
                    message = NormalizeMessage(rawMessage);
                    break;
                case "PreInvocation":
                    mappedEvent = "UserPromptSubmit";
                    message = NormalizeMessage(rawMessage);
                    break;
                case "PostInvocation":
                    mappedEvent = "PostToolUse";
                    message = NormalizeMessage(rawMessage);
                    break;
                case "PreToolUse":
                case "PostToolUse":
                    mappedEvent = rawEvent;
                    message = NormalizeMessage(rawMessage);
                    break;
                case "Stop":
                    if (string.Equals(terminationReason, "ERROR", StringComparison.OrdinalIgnoreCase)
                        || !string.IsNullOrWhiteSpace(error))
                    {
                        mappedEvent = "StopFailure";
                        message = NormalizeMessage(error ?? rawMessage ?? terminationReason);
                    }
                    else
                    {
                        mappedEvent = "Stop";
                        message = NormalizeMessage(rawMessage);
                    }
                    break;
                default:
                    mappedEvent = rawEvent;
                    message = NormalizeMessage(rawMessage);
                    break;
            }

            return WritePipeLine(AntigravityAgent, sessionId, cwd, mappedEvent, notificationType: null, toolName, message, now);
        }
    }

    /// <summary>
    /// Builds a pipe frame for a generic one-liner notification
    /// (<c>Isla.Hook.exe --notify --agent &lt;name&gt; --status working|needs_you|done|error</c>).
    /// </summary>
    public static string? BuildNotifyPipeLine(
        string? agent,
        string? status,
        string? sessionId,
        string? cwd,
        string? message,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(agent) || string.IsNullOrWhiteSpace(status))
        {
            return null;
        }

        string? mappedEvent = status.Trim().ToLowerInvariant() switch
        {
            "working" or "busy" or "running" => "UserPromptSubmit",
            "needs_you" or "needs-you" or "needsyou" or "attention" or "permission" => "PermissionRequest",
            "done" or "finished" or "stop" or "completed" => "Stop",
            "error" or "failed" or "failure" => "StopFailure",
            _ => null
        };

        if (mappedEvent is null)
        {
            return null;
        }

        string effectiveSession = string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId.Trim();
        return WritePipeLine(
            agent.Trim(),
            effectiveSession,
            cwd ?? "",
            mappedEvent,
            notificationType: null,
            toolName: null,
            NormalizeMessage(message),
            now);
    }

    /// <summary>
    /// Builds a lightweight pipe frame signaling Isla that a <c>statusLine</c>
    /// hook refreshed real subscription limits in the local cache file.
    /// </summary>
    public static string BuildRateLimitsUpdatedPipeLine(string agent, DateTimeOffset now)
    {
        string effectiveAgent = string.IsNullOrWhiteSpace(agent) ? DefaultAgent : agent.Trim().ToLowerInvariant();
        return WritePipeLine(
            effectiveAgent,
            sessionId: "statusline",
            cwd: "",
            hookEventName: RateLimitsUpdatedEventName,
            notificationType: null,
            toolName: null,
            message: null,
            now);
    }

    private static string WritePipeLine(
        string agent,
        string sessionId,
        string cwd,
        string hookEventName,
        string? notificationType,
        string? toolName,
        string? message,
        DateTimeOffset now,
        string? requestId = null,
        string? summary = null,
        bool summaryComplete = true,
        string? description = null)
    {
        // Utf8JsonWriter with default options writes compact single-line JSON
        // and escapes control characters, keeping one event per pipe line.
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer);

        writer.WriteStartObject();
        writer.WriteString("agent", agent);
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

        if (requestId is not null)
        {
            writer.WriteString("request_id", requestId);
            writer.WriteString("summary", summary ?? "");
            writer.WriteBoolean("summary_complete", summaryComplete);
            if (!string.IsNullOrEmpty(description))
            {
                writer.WriteString("description", description);
            }
        }

        writer.WriteNumber("ts", now.ToUnixTimeMilliseconds());
        writer.WriteEndObject();
        writer.Flush();

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string? TryGetToolCallName(JsonElement root)
    {
        if (root.TryGetProperty("toolCall", out JsonElement toolCall)
            && toolCall.ValueKind == JsonValueKind.Object)
        {
            string? nested = TryGetNonEmptyString(toolCall, "name");
            if (nested is not null)
            {
                return nested;
            }
        }

        return TryGetNonEmptyString(root, "toolName")
            ?? TryGetNonEmptyString(root, "tool_name");
    }

    private static string? TryGetFirstWorkspacePath(JsonElement root)
    {
        if (root.TryGetProperty("workspacePaths", out JsonElement paths)
            && paths.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in paths.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string? path = item.GetString();
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        return path;
                    }
                }
            }
        }

        return null;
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
