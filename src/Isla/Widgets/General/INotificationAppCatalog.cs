using System.Windows.Media;
using Isla.Widgets.NowPlaying;

namespace Isla.Widgets.General;

/// <summary>Raw notification sender metadata discovered from Windows Registry.</summary>
public sealed record NotificationRegistryEntry(
    string Aumid,
    string? DisplayName,
    string? IconUri,
    string? ExecutablePath = null);

/// <summary>One Start Menu shortcut used to enrich discovered notification/AI candidates with launch paths and icons.</summary>
public sealed record NotificationShortcutEntry(
    string ShortcutPath,
    string DisplayName);

/// <summary>Discovers apps the user can cherry-pick into General Space via the inline "+" picker.</summary>
public interface INotificationAppCatalog
{
    IReadOnlyList<NotificationAppCandidate> LoadCandidates();
}

/// <summary>
/// Pure filter and deduplicating catalog builder shared by <see cref="WindowsNotificationAppCatalog"/>
/// and unit tests.
/// </summary>
public static class NotificationSenderFilter
{
    private static readonly string[] ExcludedPrefixes =
    [
        "Windows.SystemToast.",
        "Windows.ActionCenter.",
        "Windows.Defender.",
        "windows.immersivecontrolpanel",
        "Microsoft.Windows.",
        "Microsoft.ScreenSketch",
        "Microsoft.YourPhone",
        "Microsoft.DesktopAppInstaller",
        "Microsoft.WindowsFeedbackHub",
        "Microsoft.WindowsStore",
        "Microsoft.WSL",
        "Microsoft.SkyDrive.Desktop",
        "Microsoft.MicrosoftOfficeHub",
        "Microsoft.SecHealthUI",
        "Microsoft.XboxGamingOverlay",
        "Microsoft.GetHelp",
        "Microsoft.Getstarted",
        "Microsoft.GamingApp",
        "NotifyIconGeneratedAumid_",
        "PlatformExperienceHelper",
        "Autodesk Installer",
    ];

    public static bool ShouldInclude(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid))
        {
            return false;
        }

        var trimmed = aumid.Trim();
        if (string.Equals(trimmed, "Isla", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Isla.exe", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Isla.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var prefix in ExcludedPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsHookSupportedAgent(string canonicalKey) =>
        string.Equals(canonicalKey, "claude", StringComparison.OrdinalIgnoreCase)
        || string.Equals(canonicalKey, "antigravity", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<NotificationAppCandidate> BuildCatalog(
        IEnumerable<NotificationRegistryEntry> notificationEntries,
        IEnumerable<RecentAppInfo> openApps,
        IEnumerable<string> detectedLocalAiKeys,
        Func<string, ImageSource?>? iconLoader = null,
        IEnumerable<NotificationShortcutEntry>? startMenuShortcuts = null,
        Func<string, ImageSource?>? aumidIconLoader = null)
    {
        var drafts = new Dictionary<string, CandidateDraft>(StringComparer.Ordinal);

        foreach (var entry in notificationEntries)
        {
            if (!ShouldInclude(entry.Aumid))
            {
                continue;
            }

            var processName = string.IsNullOrWhiteSpace(entry.ExecutablePath)
                ? null
                : Path.GetFileNameWithoutExtension(entry.ExecutablePath);
            var usableName = CleanRegistryDisplayName(entry.DisplayName);
            var key = AppTileMatcher.CanonicalKey(usableName, entry.Aumid, processName);
            if (key is "" or "app" or "isla")
            {
                continue;
            }

            var isWebAumid = IsBrowserWebAumid(entry.Aumid);
            var draft = GetOrCreate(drafts, key);

            var supportsHooks = IsHookSupportedAgent(key);
            if (supportsHooks)
            {
                draft.SupportsLiveHooks = true;
                draft.SourceKind = NotificationSourceKind.AiHooks;
            }
            else if (draft.SourceKind > NotificationSourceKind.Notifications)
            {
                draft.SourceKind = NotificationSourceKind.Notifications;
            }

            // Never persist a per-site web-push URL AUMID (shell:AppsFolder cannot launch it).
            // For Edge web-push entries, fall back to the launchable base "MSEdge" AUMID.
            var launchAumid = isWebAumid
                ? (string.Equals(key, "edge", StringComparison.Ordinal) ? "MSEdge" : null)
                : entry.Aumid.Trim();
            if (launchAumid is not null
                && (draft.AppUserModelId is null
                    || (string.Equals(draft.AppUserModelId, "MSEdge", StringComparison.Ordinal) && !isWebAumid)))
            {
                draft.AppUserModelId = launchAumid;
            }

            if (string.IsNullOrWhiteSpace(draft.ExecutablePath) && !string.IsNullOrWhiteSpace(entry.ExecutablePath))
            {
                draft.ExecutablePath = entry.ExecutablePath.Trim();
            }

            var cleanedIconPath = CleanFilePathOrUri(entry.IconUri);
            if (string.IsNullOrWhiteSpace(draft.IconPath) && cleanedIconPath is not null)
            {
                draft.IconPath = cleanedIconPath;
            }

            // Do not let a site name ("Facebook") overwrite the browser's own display name.
            if (!isWebAumid && !string.IsNullOrWhiteSpace(usableName) && !draft.HasExplicitDisplayName)
            {
                draft.DisplayName = usableName;
                draft.HasExplicitDisplayName = true;
            }

            if (draft.Icon is null && iconLoader is not null)
            {
                var iconPath = cleanedIconPath ?? entry.ExecutablePath;
                if (!string.IsNullOrWhiteSpace(iconPath))
                {
                    draft.Icon = iconLoader(iconPath);
                }
            }
        }

        foreach (var app in openApps)
        {
            var key = AppTileMatcher.CanonicalKey(app.DisplayName, null, app.ProcessName);
            if (key is "" or "app" or "isla")
            {
                continue;
            }

            var draft = GetOrCreate(drafts, key);
            if (IsHookSupportedAgent(key))
            {
                draft.SupportsLiveHooks = true;
                draft.SourceKind = NotificationSourceKind.AiHooks;
            }

            if (string.IsNullOrWhiteSpace(draft.ExecutablePath) && !string.IsNullOrWhiteSpace(app.ExecutablePath))
            {
                draft.ExecutablePath = app.ExecutablePath.Trim();
            }

            if (draft.Icon is null && app.Icon is not null)
            {
                draft.Icon = app.Icon;
            }

            if (!draft.HasExplicitDisplayName && !string.IsNullOrWhiteSpace(app.DisplayName))
            {
                draft.DisplayName = app.DisplayName.Trim();
                draft.HasExplicitDisplayName = true;
            }
        }

        foreach (var rawKey in detectedLocalAiKeys)
        {
            var key = AppTileMatcher.CanonicalKey(rawKey);
            if (key is "" or "app" or "isla")
            {
                continue;
            }

            var draft = GetOrCreate(drafts, key);
            draft.SupportsLiveHooks = true;
            draft.SourceKind = NotificationSourceKind.AiHooks;
        }

        // Enrich ONLY already-discovered candidates with Start Menu .lnk launch paths and icons,
        // so closed apps (Edge, Thunderbird, Spotify, Antigravity, Claude) launch reliably and
        // keep their real icons across restarts without flooding the picker with unrelated shortcuts.
        if (startMenuShortcuts is not null)
        {
            foreach (var shortcut in startMenuShortcuts)
            {
                if (string.IsNullOrWhiteSpace(shortcut.ShortcutPath) || string.IsNullOrWhiteSpace(shortcut.DisplayName))
                {
                    continue;
                }

                var key = AppTileMatcher.CanonicalKey(shortcut.DisplayName);
                if (!drafts.TryGetValue(key, out var draft))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(draft.ExecutablePath))
                {
                    draft.ExecutablePath = shortcut.ShortcutPath.Trim();
                }

                if (draft.Icon is null && iconLoader is not null)
                {
                    draft.Icon = iconLoader(shortcut.ShortcutPath);
                }
            }
        }

        var results = new List<NotificationAppCandidate>(drafts.Count);
        foreach (var draft in drafts.Values)
        {
            if (draft.Icon is null && aumidIconLoader is not null && !string.IsNullOrWhiteSpace(draft.AppUserModelId))
            {
                draft.Icon = aumidIconLoader(draft.AppUserModelId);
            }

            var displayName = ResolveFinalDisplayName(draft);
            results.Add(new NotificationAppCandidate(
                CanonicalKey: draft.CanonicalKey,
                DisplayName: displayName,
                AppUserModelId: draft.AppUserModelId,
                ExecutablePath: draft.ExecutablePath,
                Icon: draft.Icon,
                SupportsLiveHooks: draft.SupportsLiveHooks,
                SourceKind: draft.SourceKind,
                IconPath: draft.IconPath));
        }

        results.Sort(static (a, b) =>
        {
            var kindCmp = ((int)a.SourceKind).CompareTo((int)b.SourceKind);
            if (kindCmp != 0)
            {
                return kindCmp;
            }

            var nameCmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            if (nameCmp != 0)
            {
                return nameCmp;
            }

            return StringComparer.Ordinal.Compare(a.CanonicalKey, b.CanonicalKey);
        });

        return results;
    }

    private static CandidateDraft GetOrCreate(Dictionary<string, CandidateDraft> drafts, string key)
    {
        if (!drafts.TryGetValue(key, out var draft))
        {
            draft = new CandidateDraft(key);
            drafts[key] = draft;
        }

        return draft;
    }

    private static string ResolveFinalDisplayName(CandidateDraft draft)
    {
        if (!string.IsNullOrWhiteSpace(draft.DisplayName))
        {
            return draft.DisplayName;
        }

        var friendly = AppTileMatcher.FriendlyName(null, null, draft.CanonicalKey);
        if (!string.Equals(friendly, draft.CanonicalKey, StringComparison.Ordinal))
        {
            return friendly;
        }

        if (!string.IsNullOrWhiteSpace(draft.AppUserModelId) && !IsBrowserWebAumid(draft.AppUserModelId))
        {
            var fromAumid = AppNames.FromAppId(draft.AppUserModelId).Trim();
            if (fromAumid.Length > 0 && !fromAumid.Equals("App", StringComparison.OrdinalIgnoreCase))
            {
                return fromAumid;
            }
        }

        return draft.CanonicalKey.Length > 0
            ? char.ToUpperInvariant(draft.CanonicalKey[0]) + draft.CanonicalKey[1..]
            : draft.CanonicalKey;
    }

    private static string? CleanRegistryDisplayName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("@", StringComparison.Ordinal)
            || trimmed.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return trimmed;
    }

    private static bool IsBrowserWebAumid(string? aumid) =>
        !string.IsNullOrWhiteSpace(aumid)
        && (aumid.Contains("!https://", StringComparison.OrdinalIgnoreCase)
            || aumid.Contains("!http://", StringComparison.OrdinalIgnoreCase)
            || aumid.Contains("!chrome-extension://", StringComparison.OrdinalIgnoreCase));

    private static string? CleanFilePathOrUri(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = raw.Trim().Trim('"');
        if (cleaned.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[8..].Replace('/', '\\');
        }

        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private sealed class CandidateDraft(string canonicalKey)
    {
        public string CanonicalKey { get; } = canonicalKey;
        public string? DisplayName { get; set; }
        public bool HasExplicitDisplayName { get; set; }
        public string? AppUserModelId { get; set; }
        public string? ExecutablePath { get; set; }
        public string? IconPath { get; set; }
        public ImageSource? Icon { get; set; }
        public bool SupportsLiveHooks { get; set; }
        public NotificationSourceKind SourceKind { get; set; } = NotificationSourceKind.RunningApp;
    }
}
