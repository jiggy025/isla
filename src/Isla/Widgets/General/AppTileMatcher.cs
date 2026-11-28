using System.Globalization;
using System.Text;
using Isla.Widgets.NowPlaying;

namespace Isla.Widgets.General;

/// <summary>
/// Normalizes window process names, display names, and Windows AUMIDs into stable tile keys and labels.
/// </summary>
public static class AppTileMatcher
{
    private static readonly Dictionary<string, string> CanonicalAliases = new(StringComparer.Ordinal)
    {
        ["code"] = "vscode",
        ["vscode"] = "vscode",
        ["visualstudiocode"] = "vscode",
        ["msedge"] = "edge",
        ["microsoftedge"] = "edge",
        ["microsoftmicrosoftedgestable"] = "edge",
        ["msedgestable"] = "edge",
        ["edge"] = "edge",
        ["chrome"] = "chrome",
        ["googlechrome"] = "chrome",
        ["windowsterminal"] = "windowsterminal",
        ["wt"] = "windowsterminal",
        ["terminal"] = "windowsterminal",
        ["explorer"] = "explorer",
        ["fileexplorer"] = "explorer",
        ["windowsexplorer"] = "explorer",
        ["discord"] = "discord",
        ["discordupdater"] = "discord",
        ["claude"] = "claude",
        ["claudecode"] = "claude",
        ["codex"] = "codex",
        ["openaicodex"] = "codex",
        ["openclaw"] = "openclaw",
        ["openclawcompanion"] = "openclaw",
        ["thunderbird"] = "thunderbird",
        ["thunderbirdtoast"] = "thunderbird",
        ["mozillathunderbird"] = "thunderbird",
        ["slack"] = "slack",
        ["spotify"] = "spotify",
        ["cursor"] = "cursor",
        ["antigravity"] = "antigravity",
        ["orca"] = "orca",
        ["teams"] = "teams",
        ["msteams"] = "teams",
        ["microsoftteams"] = "teams",
        ["whatsapp"] = "whatsapp",
        ["telegram"] = "telegram",
        ["telegramdesktop"] = "telegram",
        ["messenger"] = "messenger",
        ["firefox"] = "firefox",
        ["mozillafirefox"] = "firefox",
        ["brave"] = "brave",
        ["bravebrowser"] = "brave",
        ["notepad"] = "notepad",
        ["notion"] = "notion",
        ["obsidian"] = "obsidian",
    };

    private static readonly Dictionary<string, string> FriendlyProcessNames = new(StringComparer.Ordinal)
    {
        ["code"] = "VS Code",
        ["vscode"] = "VS Code",
        ["msedge"] = "Edge",
        ["edge"] = "Edge",
        ["windowsterminal"] = "Terminal",
        ["wt"] = "Terminal",
        ["chrome"] = "Chrome",
        ["explorer"] = "Explorer",
        ["discord"] = "Discord",
        ["claude"] = "Claude",
        ["antigravity"] = "Antigravity",
        ["codex"] = "Codex",
        ["orca"] = "Orca",
        ["openclaw"] = "OpenClaw",
        ["thunderbird"] = "Thunderbird",
    };

    private static readonly HashSet<string> ClaudeHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "claude",
        "windowsterminal",
        "wt",
        "code",
        "cursor",
        "antigravity",
        "orca",
        "powershell",
        "pwsh",
        "cmd",
    };

    public static string CanonicalKey(string? appName, string? aumid = null, string? processName = null)
    {
        var normalizedAppName = NormalizeToken(appName);
        var normalizedProcess = NormalizeToken(processName);
        var aumidCandidates = ExtractAumidCandidates(aumid, out var aumidFallback);

        // Browser web-push toasts (e.g. Facebook/Messenger delivered by Edge) carry the
        // site's name alongside an Edge !https:// AUMID; collapse them onto the browser tile.
        if (IsBrowserWebNotificationAumid(aumid))
        {
            foreach (var candidate in aumidCandidates)
            {
                if (TryMatchAlias(candidate, out var browserAlias))
                {
                    return browserAlias;
                }
            }
        }

        if (TryMatchAlias(normalizedAppName, out var alias))
        {
            return alias;
        }

        foreach (var candidate in aumidCandidates)
        {
            if (TryMatchAlias(candidate, out alias))
            {
                return alias;
            }
        }

        if (TryMatchAlias(normalizedProcess, out alias))
        {
            return alias;
        }

        if (normalizedAppName.Length > 0 && !IsGenericToken(normalizedAppName))
        {
            return normalizedAppName;
        }

        if (aumidFallback.Length > 0)
        {
            return aumidFallback;
        }

        if (normalizedProcess.Length > 0)
        {
            return normalizedProcess;
        }

        if (normalizedAppName.Length > 0)
        {
            return normalizedAppName;
        }

        return "app";
    }

    public static string FriendlyName(string? fileDescription, string? productName, string processName)
    {
        var normalizedProcess = NormalizeToken(processName);
        if (FriendlyProcessNames.TryGetValue(normalizedProcess, out var friendly))
        {
            return friendly;
        }

        if (!string.IsNullOrWhiteSpace(fileDescription))
        {
            return fileDescription.Trim();
        }

        if (!string.IsNullOrWhiteSpace(productName))
        {
            return productName.Trim();
        }

        return string.IsNullOrWhiteSpace(processName) ? string.Empty : StripExe(processName.Trim());
    }

    public static bool IsClaudeHost(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        return ClaudeHosts.Contains(StripExe(processName.Trim()));
    }

    public static string FormatBadge(int count)
    {
        if (count <= 0)
        {
            return string.Empty;
        }

        return count >= 10
            ? "9+"
            : count.ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryMatchAlias(string candidate, out string canonical)
    {
        if (candidate.Length > 0 && CanonicalAliases.TryGetValue(candidate, out canonical!))
        {
            return true;
        }

        canonical = string.Empty;
        return false;
    }

    private static List<string> ExtractAumidCandidates(string? aumid, out string fallback)
    {
        var candidates = new List<string>();
        fallback = string.Empty;

        if (string.IsNullOrWhiteSpace(aumid))
        {
            return candidates;
        }

        var trimmed = aumid.Trim();
        var stem = NormalizeToken(AppNames.FromAppId(trimmed));
        var isGenericEntryPoint = stem is "" or "app" or "application";

        if (!isGenericEntryPoint)
        {
            candidates.Add(stem);
            fallback = stem;
        }

        var bang = trimmed.LastIndexOf('!');
        if (bang >= 0)
        {
            var packageFamily = trimmed[..bang];
            var underscore = packageFamily.LastIndexOf('_');
            var packageName = underscore > 0 ? packageFamily[..underscore] : packageFamily;

            var segments = packageName.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = segments.Length - 1; i >= 0; i--)
            {
                var segment = NormalizeToken(segments[i]);
                if (segment.Length > 0)
                {
                    candidates.Add(segment);
                    if (fallback.Length == 0)
                    {
                        fallback = segment;
                    }
                }
            }

            var fullPackage = NormalizeToken(packageName);
            if (fullPackage.Length > 0)
            {
                candidates.Add(fullPackage);
            }
        }
        else if (trimmed.StartsWith("com.squirrel.", StringComparison.OrdinalIgnoreCase))
        {
            var parts = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = parts.Length - 1; i >= 2; i--)
            {
                var part = NormalizeToken(parts[i]);
                if (part.Length > 0)
                {
                    candidates.Add(part);
                }
            }
        }
        else
        {
            var dash = trimmed.IndexOf('-');
            if (dash > 0)
            {
                var prefix = NormalizeToken(trimmed[..dash]);
                if (prefix.Length > 0)
                {
                    candidates.Add(prefix);
                }
            }

            if (trimmed.Contains('.'))
            {
                var parts = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                for (var i = parts.Length - 1; i >= 0; i--)
                {
                    var part = NormalizeToken(parts[i]);
                    if (part.Length > 0)
                    {
                        candidates.Add(part);
                    }
                }
            }

            var full = NormalizeToken(trimmed);
            if (full.Length > 0)
            {
                candidates.Add(full);
            }
        }

        if (fallback.Length == 0 && stem.Length > 0)
        {
            fallback = stem;
        }

        return candidates;
    }

    private static bool IsGenericToken(string token) =>
        token is "app" or "application" or "notification";

    private static bool IsBrowserWebNotificationAumid(string? aumid) =>
        !string.IsNullOrWhiteSpace(aumid)
        && (aumid.Contains("!https://", StringComparison.OrdinalIgnoreCase)
            || aumid.Contains("!http://", StringComparison.OrdinalIgnoreCase)
            || aumid.Contains("!chrome-extension://", StringComparison.OrdinalIgnoreCase));

    private static string NormalizeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = StripExe(value.Trim());
        var sb = new StringBuilder(trimmed.Length);
        foreach (var c in trimmed)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    private static string StripExe(string value) =>
        value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? value[..^4]
            : value;
}
