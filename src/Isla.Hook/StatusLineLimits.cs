using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Isla.Hook;

/// <summary>
/// A single real subscription rate-limit window (e.g., 5-hour rolling or 7-day weekly).
/// </summary>
public sealed record StatusLineLimitWindow(double UsedPercent, DateTimeOffset? ResetsAt);

/// <summary>
/// Cached subscription limit snapshot captured from an AI CLI's official <c>statusLine</c> payload.
/// </summary>
public sealed record StatusLineLimitSnapshot(
    string Agent,
    string? ModelOrPlan,
    StatusLineLimitWindow? FiveHour,
    StatusLineLimitWindow? Weekly,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Parses official <c>statusLine</c> stdin JSON from Claude Code (<c>rate_limits</c>)
/// and Antigravity CLI (<c>quota</c>) into normalized 5-hour and weekly limit snapshots.
/// </summary>
public static class StatusLineParser
{
    private static readonly string[] FiveHourKeys =
    [
        "five_hour", "fiveHour", "5h", "short_term", "shortTerm", "primary", "session"
    ];

    private static readonly string[] WeeklyKeys =
    [
        "seven_day", "sevenDay", "7d", "weekly", "week", "long_term", "longTerm", "secondary"
    ];

    private static readonly string[] CollectionKeys =
    [
        "buckets", "windows", "limits", "models"
    ];

    public static bool TryParse(
        string agent,
        string rawJson,
        DateTimeOffset now,
        out StatusLineLimitSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson);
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

            string normalizedAgent = string.IsNullOrWhiteSpace(agent)
                ? HookFraming.DefaultAgent
                : agent.Trim().ToLowerInvariant();
            string? modelOrPlan = ExtractModelOrPlan(root);

            StatusLineLimitWindow? fiveHour = null;
            StatusLineLimitWindow? weekly = null;

            if (TryGetPropertyIgnoreCase(root, "rate_limits", out JsonElement rateLimits)
                || TryGetPropertyIgnoreCase(root, "rateLimits", out rateLimits))
            {
                ExtractWindowsFromContainer(rateLimits, now, ref fiveHour, ref weekly);
            }

            if (TryGetPropertyIgnoreCase(root, "quota", out JsonElement quota))
            {
                ExtractWindowsFromContainer(quota, now, ref fiveHour, ref weekly);
            }

            if (fiveHour is null && weekly is null)
            {
                return false;
            }

            snapshot = new StatusLineLimitSnapshot(
                normalizedAgent,
                modelOrPlan,
                fiveHour,
                weekly,
                now);
            return true;
        }
    }

    /// <summary>
    /// Formats a concise single-line summary printed to stdout for the CLI's TUI status bar.
    /// </summary>
    public static string FormatStatusLineText(StatusLineLimitSnapshot snapshot)
    {
        var parts = new List<string>(2);
        if (snapshot.FiveHour is not null)
        {
            parts.Add($"5h {Math.Round(snapshot.FiveHour.UsedPercent):0}%");
        }

        if (snapshot.Weekly is not null)
        {
            parts.Add($"7d {Math.Round(snapshot.Weekly.UsedPercent):0}%");
        }

        return string.Join(" \u00B7 ", parts);
    }

    private static string? ExtractModelOrPlan(JsonElement root)
    {
        if (TryGetPropertyIgnoreCase(root, "model", out JsonElement model))
        {
            if (model.ValueKind == JsonValueKind.String)
            {
                string? s = model.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    return s.Trim();
                }
            }
            else if (model.ValueKind == JsonValueKind.Object)
            {
                string? name = TryGetString(model, "display_name")
                    ?? TryGetString(model, "displayName")
                    ?? TryGetString(model, "name")
                    ?? TryGetString(model, "id");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return name.Trim();
                }
            }
        }

        string? plan = TryGetString(root, "plan_type")
            ?? TryGetString(root, "planType")
            ?? TryGetString(root, "plan");
        return string.IsNullOrWhiteSpace(plan) ? null : plan.Trim();
    }

    private static void ExtractWindowsFromContainer(
        JsonElement container,
        DateTimeOffset now,
        ref StatusLineLimitWindow? fiveHour,
        ref StatusLineLimitWindow? weekly)
    {
        if (container.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in container.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    string? label = TryGetString(item, "label")
                        ?? TryGetString(item, "name")
                        ?? TryGetString(item, "window")
                        ?? TryGetString(item, "period")
                        ?? TryGetString(item, "id");
                    TryAssignWindow(item, label, now, ref fiveHour, ref weekly);
                }
            }
            return;
        }

        if (container.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        // 1. Named explicit five-hour and weekly entries.
        foreach (string key in FiveHourKeys)
        {
            if (TryGetPropertyIgnoreCase(container, key, out JsonElement el)
                && el.ValueKind == JsonValueKind.Object
                && TryParseWindow(el, now, out StatusLineLimitWindow? win))
            {
                fiveHour = PickMoreConstrained(fiveHour, win!);
            }
        }

        foreach (string key in WeeklyKeys)
        {
            if (TryGetPropertyIgnoreCase(container, key, out JsonElement el)
                && el.ValueKind == JsonValueKind.Object
                && TryParseWindow(el, now, out StatusLineLimitWindow? win))
            {
                weekly = PickMoreConstrained(weekly, win!);
            }
        }

        // 2. Nested bucket/model collections (arrays or keyed maps).
        foreach (string key in CollectionKeys)
        {
            if (TryGetPropertyIgnoreCase(container, key, out JsonElement nested))
            {
                ExtractWindowsFromContainer(nested, now, ref fiveHour, ref weekly);
            }
        }

        // 3. Flat single-bucket object directly on the container itself.
        if (TryParseWindow(container, now, out StatusLineLimitWindow? directWin))
        {
            string? label = TryGetString(container, "label")
                ?? TryGetString(container, "name")
                ?? TryGetString(container, "window");
            AssignClassifiedWindow(directWin!, label, now, ref fiveHour, ref weekly);
        }

        // 4. Any arbitrary child objects (e.g., per-model quota map keyed by model id).
        foreach (JsonProperty prop in container.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (IsKnownKey(prop.Name, FiveHourKeys)
                || IsKnownKey(prop.Name, WeeklyKeys)
                || IsKnownKey(prop.Name, CollectionKeys))
            {
                continue;
            }

            TryAssignWindow(prop.Value, prop.Name, now, ref fiveHour, ref weekly);
        }
    }

    private static void TryAssignWindow(
        JsonElement element,
        string? label,
        DateTimeOffset now,
        ref StatusLineLimitWindow? fiveHour,
        ref StatusLineLimitWindow? weekly)
    {
        if (!TryParseWindow(element, now, out StatusLineLimitWindow? win))
        {
            return;
        }

        AssignClassifiedWindow(win!, label, now, ref fiveHour, ref weekly);
    }

    private static void AssignClassifiedWindow(
        StatusLineLimitWindow win,
        string? label,
        DateTimeOffset now,
        ref StatusLineLimitWindow? fiveHour,
        ref StatusLineLimitWindow? weekly)
    {
        if (IsWeeklyHint(label))
        {
            weekly = PickMoreConstrained(weekly, win);
            return;
        }

        if (IsFiveHourHint(label))
        {
            fiveHour = PickMoreConstrained(fiveHour, win);
            return;
        }

        if (win.ResetsAt.HasValue && (win.ResetsAt.Value - now) > TimeSpan.FromHours(24))
        {
            weekly = PickMoreConstrained(weekly, win);
        }
        else
        {
            fiveHour = PickMoreConstrained(fiveHour, win);
        }
    }

    private static bool IsWeeklyHint(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        string lower = label.ToLowerInvariant();
        return lower.Contains("week", StringComparison.Ordinal)
            || lower.Contains("7d", StringComparison.Ordinal)
            || lower.Contains("seven", StringComparison.Ordinal)
            || lower.Contains("long", StringComparison.Ordinal)
            || lower.Contains("secondary", StringComparison.Ordinal);
    }

    private static bool IsFiveHourHint(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        string lower = label.ToLowerInvariant();
        return lower.Contains("5h", StringComparison.Ordinal)
            || lower.Contains("five", StringComparison.Ordinal)
            || lower.Contains("hour", StringComparison.Ordinal)
            || lower.Contains("short", StringComparison.Ordinal)
            || lower.Contains("primary", StringComparison.Ordinal)
            || lower.Contains("session", StringComparison.Ordinal);
    }

    private static StatusLineLimitWindow PickMoreConstrained(
        StatusLineLimitWindow? existing,
        StatusLineLimitWindow candidate)
    {
        if (existing is null)
        {
            return candidate;
        }

        if (candidate.UsedPercent > existing.UsedPercent)
        {
            return candidate;
        }

        if (Math.Abs(candidate.UsedPercent - existing.UsedPercent) < 0.001
            && existing.ResetsAt is null
            && candidate.ResetsAt is not null)
        {
            return candidate;
        }

        return existing;
    }

    private static bool TryParseWindow(
        JsonElement el,
        DateTimeOffset now,
        out StatusLineLimitWindow? window)
    {
        window = null;
        if (!TryExtractUsedPercent(el, out double usedPercent))
        {
            return false;
        }

        double clamped = Math.Round(Math.Clamp(usedPercent, 0.0, 100.0), 4);
        DateTimeOffset? resetsAt = TryExtractResetsAt(el, now);
        window = new StatusLineLimitWindow(clamped, resetsAt);
        return true;
    }

    private static bool TryExtractUsedPercent(JsonElement el, out double usedPercent)
    {
        if (TryGetDouble(el, "used_percentage", out double val)
            || TryGetDouble(el, "usedPercentage", out val)
            || TryGetDouble(el, "used_percent", out val)
            || TryGetDouble(el, "usedPercent", out val))
        {
            usedPercent = val;
            return true;
        }

        if (TryGetDouble(el, "used_fraction", out val)
            || TryGetDouble(el, "usedFraction", out val))
        {
            usedPercent = val * 100.0;
            return true;
        }

        if (TryGetDouble(el, "remaining_fraction", out val)
            || TryGetDouble(el, "remainingFraction", out val))
        {
            usedPercent = (1.0 - val) * 100.0;
            return true;
        }

        if (TryGetDouble(el, "remaining_percentage", out val)
            || TryGetDouble(el, "remainingPercentage", out val)
            || TryGetDouble(el, "remaining_percent", out val)
            || TryGetDouble(el, "remainingPercent", out val))
        {
            usedPercent = 100.0 - val;
            return true;
        }

        if ((TryGetDouble(el, "total_amount", out double total)
                || TryGetDouble(el, "totalAmount", out total)
                || TryGetDouble(el, "limit", out total)
                || TryGetDouble(el, "total", out total))
            && total > 0)
        {
            if (TryGetDouble(el, "remaining_amount", out double remaining)
                || TryGetDouble(el, "remainingAmount", out remaining)
                || TryGetDouble(el, "remaining", out remaining))
            {
                usedPercent = (1.0 - (remaining / total)) * 100.0;
                return true;
            }

            if (TryGetDouble(el, "used_amount", out double used)
                || TryGetDouble(el, "usedAmount", out used)
                || TryGetDouble(el, "used", out used))
            {
                usedPercent = (used / total) * 100.0;
                return true;
            }
        }

        usedPercent = 0;
        return false;
    }

    private static DateTimeOffset? TryExtractResetsAt(JsonElement el, DateTimeOffset now)
    {
        string[] timestampKeys = ["resets_at", "resetsAt", "reset_at", "resetAt", "reset_time", "resetTime"];
        foreach (string key in timestampKeys)
        {
            if (!TryGetPropertyIgnoreCase(el, key, out JsonElement prop))
            {
                continue;
            }

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out double rawNum) && rawNum > 0)
            {
                long unix = (long)Math.Round(rawNum);
                return unix > 10_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(unix)
                    : DateTimeOffset.FromUnixTimeSeconds(unix);
            }

            if (prop.ValueKind == JsonValueKind.String)
            {
                string? rawStr = prop.GetString();
                if (!string.IsNullOrWhiteSpace(rawStr)
                    && DateTimeOffset.TryParse(
                        rawStr,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out DateTimeOffset parsed))
                {
                    return parsed;
                }
            }
        }

        if ((TryGetDouble(el, "reset_in_seconds", out double secs)
                || TryGetDouble(el, "resetInSeconds", out secs)
                || TryGetDouble(el, "resets_in_seconds", out secs)
                || TryGetDouble(el, "resetsInSeconds", out secs))
            && secs >= 0)
        {
            return now.AddSeconds(secs);
        }

        return null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }

            foreach (JsonProperty prop in obj.EnumerateObject())
            {
                if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetDouble(JsonElement obj, string name, out double value)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out JsonElement prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetDouble(out double parsed)
            && !double.IsNaN(parsed)
            && !double.IsInfinity(parsed))
        {
            value = parsed;
            return true;
        }

        value = 0;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string name)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out JsonElement prop)
            && prop.ValueKind == JsonValueKind.String)
        {
            string? val = prop.GetString();
            return string.IsNullOrWhiteSpace(val) ? null : val;
        }

        return null;
    }

    private static bool IsKnownKey(string candidate, string[] keys)
    {
        foreach (string key in keys)
        {
            if (candidate.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Persists per-provider <see cref="StatusLineLimitSnapshot"/> entries in
/// <c>%APPDATA%\Isla\ai-limits-cache.json</c> using atomic file swaps.
/// </summary>
public static class AiLimitsCacheStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private sealed class CacheFileEnvelope
    {
        public Dictionary<string, StatusLineLimitSnapshot> Providers { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    public static string DefaultCachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Isla",
        "ai-limits-cache.json");

    public static IReadOnlyDictionary<string, StatusLineLimitSnapshot> ReadAll(string cachePath)
    {
        var empty = new Dictionary<string, StatusLineLimitSnapshot>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(cachePath) || !File.Exists(cachePath))
        {
            return empty;
        }

        try
        {
            string json = File.ReadAllText(cachePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return empty;
            }

            CacheFileEnvelope? envelope = JsonSerializer.Deserialize<CacheFileEnvelope>(json, SerializerOptions);
            if (envelope?.Providers is null)
            {
                return empty;
            }

            return new Dictionary<string, StatusLineLimitSnapshot>(envelope.Providers, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return empty;
        }
    }

    public static StatusLineLimitSnapshot? ReadProvider(string cachePath, string agent)
    {
        if (string.IsNullOrWhiteSpace(agent))
        {
            return null;
        }

        IReadOnlyDictionary<string, StatusLineLimitSnapshot> all = ReadAll(cachePath);
        return all.TryGetValue(agent.Trim(), out StatusLineLimitSnapshot? snapshot) ? snapshot : null;
    }

    public static void Upsert(string cachePath, StatusLineLimitSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cachePath);
        ArgumentNullException.ThrowIfNull(snapshot);

        var current = new Dictionary<string, StatusLineLimitSnapshot>(
            ReadAll(cachePath),
            StringComparer.OrdinalIgnoreCase);

        string key = string.IsNullOrWhiteSpace(snapshot.Agent)
            ? HookFraming.DefaultAgent
            : snapshot.Agent.Trim().ToLowerInvariant();
        current[key] = snapshot with { Agent = key };

        string? parentDir = Path.GetDirectoryName(cachePath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string serialized = JsonSerializer.Serialize(
            new CacheFileEnvelope { Providers = current },
            SerializerOptions);

        string tempPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, serialized, Utf8NoBom);
            File.Move(tempPath, cachePath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }

            File.WriteAllText(cachePath, serialized, Utf8NoBom);
        }
    }
}

/// <summary>
/// Safely and idempotently merges or removes Isla's <c>statusLine</c> command in
/// Claude Code (<c>~/.claude/settings.json</c>) and Antigravity CLI
/// (<c>~/.gemini/antigravity-cli/settings.json</c>).
/// </summary>
public static class StatusLineMerger
{
    private const string StatusLineKey = "statusLine";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public static string MergeClaude(string existingJson, string hookExePath)
    {
        JsonObject root = ParseRootObject(existingJson, "Claude settings");
        string command = $"{ClaudeHooksMerger.FormatHookCommand(hookExePath)} --statusline --agent {HookFraming.DefaultAgent}";

        root[StatusLineKey] = new JsonObject
        {
            ["type"] = "command",
            ["command"] = command
        };

        return root.ToJsonString(SerializerOptions);
    }

    public static string RemoveClaude(string existingJson)
    {
        JsonObject root = ParseRootObject(existingJson, "Claude settings");
        if (IsIslaStatusLineObject(root[StatusLineKey], requireEnabled: false))
        {
            root.Remove(StatusLineKey);
        }

        return root.ToJsonString(SerializerOptions);
    }

    public static bool IsClaudeInstalled(string? existingJson)
        => IsInstalledCore(existingJson, HookFraming.DefaultAgent);

    public static string MergeAntigravity(string existingJson, string hookExePath)
    {
        JsonObject root = ParseRootObject(existingJson, "Antigravity CLI settings");
        string command = $"{ClaudeHooksMerger.FormatHookCommand(hookExePath)} --statusline --agent {HookFraming.AntigravityAgent}";

        root[StatusLineKey] = new JsonObject
        {
            ["type"] = "command",
            ["command"] = command,
            ["enabled"] = true
        };

        return root.ToJsonString(SerializerOptions);
    }

    public static string RemoveAntigravity(string existingJson)
    {
        JsonObject root = ParseRootObject(existingJson, "Antigravity CLI settings");
        if (IsIslaStatusLineObject(root[StatusLineKey], requireEnabled: false))
        {
            root.Remove(StatusLineKey);
        }

        return root.ToJsonString(SerializerOptions);
    }

    public static bool IsAntigravityInstalled(string? existingJson)
        => IsInstalledCore(existingJson, HookFraming.AntigravityAgent);

    internal static bool IsIslaStatusLineCommand(string? command)
        => TryParseStatusLineAgent(command, out _);

    /// <summary>
    /// True when the settings' statusLine runs exactly <paramref name="hookExePath"/> (slash
    /// direction and case ignored). False for another Isla's hook, e.g. a development build
    /// that claimed the statusLine while it was running.
    /// </summary>
    public static bool UsesHookExe(string? existingJson, string hookExePath)
    {
        if (string.IsNullOrWhiteSpace(existingJson) || string.IsNullOrWhiteSpace(hookExePath))
        {
            return false;
        }

        try
        {
            if (JsonNode.Parse(existingJson, documentOptions: ParseOptions) is not JsonObject root
                || root[StatusLineKey] is not JsonObject statusObj
                || statusObj["command"] is not JsonValue cmdVal
                || !cmdVal.TryGetValue(out string? command))
            {
                return false;
            }

            static string Normalize(string s) => s.Replace('\\', '/').Trim();
            return Normalize(command).Contains(Normalize(hookExePath), StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsInstalledCore(string? existingJson, string expectedAgent)
    {
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            return false;
        }

        try
        {
            if (JsonNode.Parse(existingJson, documentOptions: ParseOptions) is not JsonObject root)
            {
                return false;
            }

            if (!IsIslaStatusLineObject(root[StatusLineKey], requireEnabled: true))
            {
                return false;
            }

            var statusObj = root[StatusLineKey]!.AsObject();
            if (statusObj["command"] is JsonValue cmdVal
                && cmdVal.TryGetValue(out string? cmd)
                && TryParseStatusLineAgent(cmd, out string parsedAgent))
            {
                return string.Equals(parsedAgent, expectedAgent, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Validates that <paramref name="command"/> invokes <c>Isla.Hook.exe</c> with <c>--statusline</c>
    /// and extracts the configured <c>--agent</c> strictly from the arguments tail after the executable
    /// path (so directory names like <c>E:/antigravity/...</c> never confuse agent detection).
    /// </summary>
    private static bool TryParseStatusLineAgent(string? command, out string agent)
    {
        agent = HookFraming.DefaultAgent;
        if (string.IsNullOrWhiteSpace(command) || !ClaudeHooksMerger.IsIslaHookCommand(command))
        {
            return false;
        }

        const string hookExe = "Isla.Hook.exe";
        int idx = command.IndexOf(hookExe, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return false;
        }

        int tailStart = idx + hookExe.Length;
        if (tailStart < command.Length && command[tailStart] == '"')
        {
            tailStart++;
        }

        string tail = tailStart < command.Length ? command[tailStart..] : "";
        string[] tokens = tail.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        bool hasStatusLine = false;
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i].Trim('"');
            if (token.Equals("--statusline", StringComparison.OrdinalIgnoreCase))
            {
                hasStatusLine = true;
            }
            else if (token.Equals("--agent", StringComparison.OrdinalIgnoreCase) && i + 1 < tokens.Length)
            {
                string next = tokens[++i].Trim('"');
                if (!string.IsNullOrWhiteSpace(next))
                {
                    agent = next;
                }
            }
            else if (token.StartsWith("--agent=", StringComparison.OrdinalIgnoreCase))
            {
                string val = token["--agent=".Length..].Trim('"');
                if (!string.IsNullOrWhiteSpace(val))
                {
                    agent = val;
                }
            }
        }

        return hasStatusLine;
    }

    private static bool IsIslaStatusLineObject(JsonNode? node, bool requireEnabled)
    {
        if (node is not JsonObject obj)
        {
            return false;
        }

        if (requireEnabled
            && obj["enabled"] is JsonValue enabledVal
            && enabledVal.TryGetValue(out bool enabled)
            && !enabled)
        {
            return false;
        }

        return obj["command"] is JsonValue cmdVal
            && cmdVal.TryGetValue(out string? cmd)
            && IsIslaStatusLineCommand(cmd);
    }

    private static JsonObject ParseRootObject(string existingJson, string label)
    {
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            return new JsonObject();
        }

        JsonNode? node = JsonNode.Parse(existingJson, documentOptions: ParseOptions);
        if (node is not JsonObject root)
        {
            throw new InvalidOperationException($"{label} JSON root must be a JSON object.");
        }

        return root;
    }
}
