using System.Text.Json;
using System.Text.Json.Nodes;

namespace Isla.Hook;

/// <summary>
/// Safely and idempotently merges or removes Isla's Claude Code hook entries
/// in <c>~/.claude/settings.json</c> while preserving all unrelated keys and hooks.
/// </summary>
public static class ClaudeHooksMerger
{
    private const string HookExeFileName = "Isla.Hook.exe";
    private const string PermissionRequestEvent = "PermissionRequest";
    public const int HookTimeoutSeconds = 5;
    public const int PermissionRequestTimeoutSeconds = 330;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public static IReadOnlyList<string> UnmatchedEvents { get; } =
    [
        "SessionStart",
        "UserPromptSubmit",
        "Stop",
        "StopFailure",
        "SessionEnd"
    ];

    public static IReadOnlyList<string> MatchedEvents { get; } =
    [
        "PreToolUse",
        "PostToolUse",
        "PostToolUseFailure",
        PermissionRequestEvent,
        "Elicitation",
        "ElicitationResult",
        "Notification"
    ];

    /// <summary>
    /// Merges Isla's hook command into every event in <see cref="UnmatchedEvents"/>
    /// and <see cref="MatchedEvents"/> without altering any other keys or hooks.
    /// Existing Isla hook entries are updated in-place instead of duplicated.
    /// </summary>
    public static string Merge(string existingJson, string hookExePath)
    {
        string normalizedPath = FormatHookCommand(hookExePath);
        JsonObject root = ParseRootObject(existingJson);

        if (root["hooks"] is null)
        {
            root["hooks"] = new JsonObject();
        }
        else if (root["hooks"] is not JsonObject)
        {
            throw new InvalidOperationException("Claude settings 'hooks' property must be a JSON object.");
        }

        var hooksObj = root["hooks"]!.AsObject();

        foreach (string eventName in UnmatchedEvents)
        {
            MergeEvent(hooksObj, eventName, normalizedPath, matched: false);
        }

        foreach (string eventName in MatchedEvents)
        {
            MergeEvent(hooksObj, eventName, normalizedPath, matched: true);
        }

        return root.ToJsonString(SerializerOptions);
    }

    /// <summary>
    /// Removes only Isla hook entries from <c>hooks</c>, cleaning up wrapper objects
    /// and event arrays that become empty as a result while leaving all other hooks
    /// and top-level keys untouched.
    /// </summary>
    public static string Remove(string existingJson)
    {
        JsonObject root = ParseRootObject(existingJson);

        if (root["hooks"] is not JsonObject hooksObj)
        {
            return root.ToJsonString(SerializerOptions);
        }

        foreach (var (eventName, eventNode) in hooksObj.ToList())
        {
            if (eventNode is not JsonArray eventArray)
            {
                continue;
            }

            bool removedFromEvent = false;

            for (int i = eventArray.Count - 1; i >= 0; i--)
            {
                if (eventArray[i] is not JsonObject wrapper || wrapper["hooks"] is not JsonArray innerHooks)
                {
                    continue;
                }

                bool removedFromWrapper = false;
                for (int j = innerHooks.Count - 1; j >= 0; j--)
                {
                    if (innerHooks[j] is JsonObject hookObj &&
                        TryGetString(hookObj, "command", out string? cmd) &&
                        IsIslaHookCommand(cmd))
                    {
                        innerHooks.RemoveAt(j);
                        removedFromWrapper = true;
                        removedFromEvent = true;
                    }
                }

                if (removedFromWrapper && innerHooks.Count == 0)
                {
                    eventArray.RemoveAt(i);
                }
            }

            if (removedFromEvent && eventArray.Count == 0)
            {
                hooksObj.Remove(eventName);
            }
        }

        return root.ToJsonString(SerializerOptions);
    }

    /// <summary>
    /// Updates Isla's <c>PermissionRequest</c> hook entry timeout to
    /// <see cref="PermissionRequestTimeoutSeconds"/> when it currently has another value.
    /// Returns <see langword="false"/> without producing a rewrite when no Isla
    /// <c>PermissionRequest</c> entry exists or all such entries already use that timeout.
    /// </summary>
    public static bool TryEnsurePermissionTimeout(string existingJson, out string updatedJson)
    {
        updatedJson = existingJson;
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            return false;
        }

        JsonObject root = ParseRootObject(existingJson);
        if (root["hooks"] is not JsonObject hooksObj || hooksObj[PermissionRequestEvent] is not JsonArray eventArray)
        {
            return false;
        }

        bool changed = false;
        foreach (JsonNode? wrapperNode in eventArray)
        {
            if (wrapperNode is not JsonObject wrapper || wrapper["hooks"] is not JsonArray innerHooks)
            {
                continue;
            }

            foreach (JsonNode? hookNode in innerHooks)
            {
                if (hookNode is not JsonObject hookObj
                    || !TryGetString(hookObj, "command", out string? cmd)
                    || !IsIslaHookCommand(cmd))
                {
                    continue;
                }

                if (!TryGetInt32(hookObj, "timeout", out int timeout) || timeout != PermissionRequestTimeoutSeconds)
                {
                    hookObj["timeout"] = PermissionRequestTimeoutSeconds;
                    changed = true;
                }
            }
        }

        if (!changed)
        {
            return false;
        }

        updatedJson = root.ToJsonString(SerializerOptions);
        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> when the given Claude settings JSON contains at least one
    /// Isla hook entry. Never throws on empty or malformed JSON.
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
                || root["hooks"] is not JsonObject hooksObj)
            {
                return false;
            }

            foreach (var (_, eventNode) in hooksObj)
            {
                if (eventNode is not JsonArray eventArray)
                {
                    continue;
                }

                foreach (JsonNode? wrapperNode in eventArray)
                {
                    if (wrapperNode is not JsonObject wrapper || wrapper["hooks"] is not JsonArray innerHooks)
                    {
                        continue;
                    }

                    foreach (JsonNode? hookNode in innerHooks)
                    {
                        if (hookNode is JsonObject hookObj
                            && TryGetString(hookObj, "command", out string? cmd)
                            && IsIslaHookCommand(cmd))
                        {
                            return true;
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

    private static void MergeEvent(JsonObject hooksObj, string eventName, string normalizedPath, bool matched)
    {
        if (hooksObj[eventName] is null)
        {
            hooksObj[eventName] = new JsonArray();
        }
        else if (hooksObj[eventName] is not JsonArray)
        {
            throw new InvalidOperationException($"Claude settings 'hooks.{eventName}' property must be a JSON array.");
        }

        var eventArray = hooksObj[eventName]!.AsArray();
        bool updatedFirst = false;

        for (int i = 0; i < eventArray.Count; i++)
        {
            if (eventArray[i] is not JsonObject wrapper || wrapper["hooks"] is not JsonArray innerHooks)
            {
                continue;
            }

            for (int j = 0; j < innerHooks.Count; j++)
            {
                if (innerHooks[j] is not JsonObject hookObj ||
                    !TryGetString(hookObj, "command", out string? cmd) ||
                    !IsIslaHookCommand(cmd))
                {
                    continue;
                }

                if (!updatedFirst)
                {
                    hookObj["type"] = "command";
                    hookObj["command"] = normalizedPath;
                    hookObj["timeout"] = TimeoutFor(eventName);

                    if (innerHooks.Count == 1)
                    {
                        if (matched)
                        {
                            wrapper["matcher"] = "*";
                        }
                        else
                        {
                            wrapper.Remove("matcher");
                        }
                    }

                    updatedFirst = true;
                }
                else
                {
                    innerHooks.RemoveAt(j);
                    j--;
                }
            }

            if (innerHooks.Count == 0)
            {
                eventArray.RemoveAt(i);
                i--;
            }
        }

        if (!updatedFirst)
        {
            var wrapper = new JsonObject();
            if (matched)
            {
                wrapper["matcher"] = "*";
            }

            wrapper["hooks"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = normalizedPath,
                    ["timeout"] = TimeoutFor(eventName)
                }
            };

            eventArray.Add(wrapper);
        }
    }

    internal static string FormatHookCommand(string hookExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hookExePath);

        string unquoted = hookExePath.Trim().Trim('"').Trim();
        if (string.IsNullOrWhiteSpace(unquoted))
        {
            throw new ArgumentException("Hook executable path cannot be empty.", nameof(hookExePath));
        }

        string normalized = unquoted.Replace('\\', '/');
        return normalized.Any(char.IsWhiteSpace) ? $"\"{normalized}\"" : normalized;
    }

    private static JsonObject ParseRootObject(string existingJson)
    {
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            return new JsonObject();
        }

        JsonNode? node = JsonNode.Parse(existingJson, documentOptions: ParseOptions);
        if (node is not JsonObject root)
        {
            throw new InvalidOperationException("Claude settings JSON root must be a JSON object.");
        }

        return root;
    }

    private static int TimeoutFor(string eventName) =>
        string.Equals(eventName, PermissionRequestEvent, StringComparison.Ordinal)
            ? PermissionRequestTimeoutSeconds
            : HookTimeoutSeconds;

    private static bool TryGetString(JsonObject obj, string propertyName, out string? value)
    {
        value = null;
        if (obj[propertyName] is not JsonValue jsonValue)
        {
            return false;
        }

        return jsonValue.TryGetValue(out value);
    }

    private static bool TryGetInt32(JsonObject obj, string propertyName, out int value)
    {
        value = 0;
        if (obj[propertyName] is not JsonValue jsonValue)
        {
            return false;
        }

        return jsonValue.TryGetValue(out value);
    }

    internal static bool IsIslaHookCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        int searchStart = 0;
        while (searchStart < command.Length)
        {
            int idx = command.IndexOf(HookExeFileName, searchStart, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return false;
            }

            bool validBefore = idx == 0 || command[idx - 1] is '/' or '\\' or '"' || char.IsWhiteSpace(command[idx - 1]);
            int afterIdx = idx + HookExeFileName.Length;
            bool validAfter = afterIdx == command.Length || command[afterIdx] is '"' || char.IsWhiteSpace(command[afterIdx]);

            if (validBefore && validAfter)
            {
                return true;
            }

            searchStart = idx + 1;
        }

        return false;
    }
}
