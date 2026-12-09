using System.Text.Json;
using System.Text.Json.Nodes;

namespace Isla.Hook;

/// <summary>
/// Safely and idempotently merges or removes Isla's Antigravity hook group (<c>"isla"</c>)
/// in <c>~/.gemini/config/hooks.json</c> while preserving all sibling hook groups untouched.
/// Per Antigravity's hooks schema, <c>SessionStart</c>, <c>PreInvocation</c>, and <c>Stop</c>
/// use flat handler arrays while <c>PostToolUse</c> uses a matcher-grouped array.
/// <c>PreToolUse</c> is deliberately omitted: Isla never decides tool permissions on its own
/// (Antigravity stays observe-only; for Claude, Isla only relays the user's click via <c>PermissionRequest</c> when enabled).
/// </summary>
public static class AntigravityHooksMerger
{
    public const string GroupName = "isla";
    private const int HookTimeoutSeconds = 5;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public static IReadOnlyList<string> FlatEvents { get; } =
    [
        "SessionStart",
        "PreInvocation",
        "Stop"
    ];

    public static IReadOnlyList<string> GroupedEvents { get; } =
    [
        "PostToolUse"
    ];

    /// <summary>
    /// Creates or replaces only the top-level <c>"isla"</c> hook group in
    /// <c>~/.gemini/config/hooks.json</c>, leaving sibling hook groups untouched.
    /// </summary>
    public static string Merge(string existingJson, string hookExePath)
    {
        string command = $"{ClaudeHooksMerger.FormatHookCommand(hookExePath)} --agent {HookFraming.AntigravityAgent}";
        JsonObject root = ParseRootObject(existingJson);

        var islaGroup = new JsonObject();

        foreach (string eventName in FlatEvents)
        {
            islaGroup[eventName] = new JsonArray
            {
                CreateHandler(command)
            };
        }

        foreach (string eventName in GroupedEvents)
        {
            islaGroup[eventName] = new JsonArray
            {
                new JsonObject
                {
                    ["matcher"] = "*",
                    ["hooks"] = new JsonArray
                    {
                        CreateHandler(command)
                    }
                }
            };
        }

        root[GroupName] = islaGroup;
        return root.ToJsonString(SerializerOptions);
    }

    /// <summary>
    /// Removes only the top-level <c>"isla"</c> hook group, leaving all other groups intact.
    /// </summary>
    public static string Remove(string existingJson)
    {
        JsonObject root = ParseRootObject(existingJson);
        root.Remove(GroupName);
        return root.ToJsonString(SerializerOptions);
    }

    /// <summary>
    /// Returns <see langword="true"/> when the given <c>hooks.json</c> text contains an
    /// <c>"isla"</c> hook group invoking <c>Isla.Hook.exe</c>. Never throws on invalid JSON.
    /// </summary>
    public static bool IsInstalled(string? existingJson)
    {
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            return false;
        }

        try
        {
            if (JsonNode.Parse(existingJson, documentOptions: ParseOptions) is not JsonObject root
                || root[GroupName] is not JsonObject islaGroup)
            {
                return false;
            }

            foreach (var (_, eventNode) in islaGroup)
            {
                if (eventNode is not JsonArray arr)
                {
                    continue;
                }

                foreach (JsonNode? entry in arr)
                {
                    if (entry is not JsonObject obj)
                    {
                        continue;
                    }

                    if (obj["command"] is JsonValue directCmd
                        && directCmd.TryGetValue(out string? cmdStr)
                        && ClaudeHooksMerger.IsIslaHookCommand(cmdStr))
                    {
                        return true;
                    }

                    if (obj["hooks"] is JsonArray innerHooks)
                    {
                        foreach (JsonNode? inner in innerHooks)
                        {
                            if (inner is JsonObject innerObj
                                && innerObj["command"] is JsonValue innerCmd
                                && innerCmd.TryGetValue(out string? innerCmdStr)
                                && ClaudeHooksMerger.IsIslaHookCommand(innerCmdStr))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonObject CreateHandler(string command) => new()
    {
        ["type"] = "command",
        ["command"] = command,
        ["timeout"] = HookTimeoutSeconds
    };

    private static JsonObject ParseRootObject(string existingJson)
    {
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            return new JsonObject();
        }

        JsonNode? node = JsonNode.Parse(existingJson, documentOptions: ParseOptions);
        if (node is not JsonObject root)
        {
            throw new InvalidOperationException("Antigravity hooks.json root must be a JSON object.");
        }

        return root;
    }
}
