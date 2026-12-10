using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace Isla.Widgets.Claude;

/// <summary>
/// One parsed hook event emitted by an AI agent (Claude Code, Antigravity, or generic
/// <c>--notify</c> helper) via <c>Isla.Hook</c>.
/// Immutable so it can be passed safely from the pipe reader to the UI thread.
/// </summary>
public sealed record ClaudeHookEvent(
    string SessionId,
    string Cwd,
    string EventName,
    string? NotificationType,
    string? ToolName,
    string? Message,
    DateTimeOffset Timestamp,
    string Agent = "claude",
    string? RequestId = null,
    string? Summary = null,
    bool SummaryComplete = false,
    string? Description = null);

/// <summary>
/// Parses single-line UTF-8 JSON frames emitted by <c>Isla.Hook</c> into
/// <see cref="ClaudeHookEvent"/> records while enforcing strict size and schema bounds.
/// </summary>
public static class ClaudeEventParser
{
    public const int MaxLineBytes = 64 * 1024;

    /// <summary>
    /// Attempts to parse one newline-free JSON line into a <see cref="ClaudeHookEvent"/>.
    /// Returns <see langword="false"/> if the line is empty, larger than
    /// <see cref="MaxLineBytes"/> UTF-8 bytes, malformed JSON, or missing required fields.
    /// </summary>
    public static bool TryParse(string? line, [NotNullWhen(true)] out ClaudeHookEvent? evt)
    {
        evt = null;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        if (line.Length > MaxLineBytes || Encoding.UTF8.GetByteCount(line) > MaxLineBytes)
        {
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return false;
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            string? sessionId = TryGetNonEmptyString(root, "session_id");
            string? eventName = TryGetNonEmptyString(root, "hook_event_name");
            if (sessionId is null || eventName is null)
            {
                return false;
            }

            string agent = TryGetNonEmptyString(root, "agent") ?? "claude";
            string cwd = GetOptionalString(root, "cwd") ?? "";
            string? notificationType = TryGetNonEmptyString(root, "notification_type");
            string? toolName = TryGetNonEmptyString(root, "tool_name");
            string? message = TryGetNonEmptyString(root, "message");
            DateTimeOffset timestamp = ParseTimestamp(root);

            evt = new ClaudeHookEvent(
                SessionId: sessionId,
                Cwd: cwd,
                EventName: eventName,
                NotificationType: notificationType,
                ToolName: toolName,
                Message: message,
                Timestamp: timestamp,
                Agent: agent,
                RequestId: TryGetNonEmptyString(root, "request_id"),
                Summary: GetOptionalString(root, "summary"),
                SummaryComplete: root.TryGetProperty("summary_complete", out JsonElement sc)
                    && sc.ValueKind == JsonValueKind.True,
                Description: GetOptionalString(root, "description"));
            return true;
        }
    }

    private static DateTimeOffset ParseTimestamp(JsonElement root)
    {
        if (root.TryGetProperty("ts", out JsonElement tsProp)
            && tsProp.ValueKind == JsonValueKind.Number
            && tsProp.TryGetInt64(out long unixMs))
        {
            try
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
            }
            catch (ArgumentOutOfRangeException)
            {
                // Fall back to current UTC time if the timestamp is outside DateTimeOffset range.
            }
        }

        return DateTimeOffset.UtcNow;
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
}
