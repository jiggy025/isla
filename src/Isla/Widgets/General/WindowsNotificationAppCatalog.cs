using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Isla.Widgets.Launcher;
using Isla.Widgets.NowPlaying;
using Microsoft.Win32;

namespace Isla.Widgets.General;

/// <summary>
/// Queries Windows' per-user notification sender registry, AppUserModelId metadata,
/// live open windows, and local AI config folders on demand (only when the user clicks "+").
/// Zero background polling or startup cost.
/// </summary>
public sealed class WindowsNotificationAppCatalog : INotificationAppCatalog
{
    private const string NotificationsSettingsPath = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string UserAumidRootPath = @"Software\Classes\AppUserModelId";

    private readonly IRecentAppsTracker recentApps;

    // The picker rebuilds this list every time it opens; icons don't change, so ask Windows once.
    private readonly Func<string, ImageSource?> exeIconFor = LookupCache.Memoize<ImageSource>(TryLoadIconFromPath);
    private readonly Func<string, ImageSource?> appIdIconFor =
        LookupCache.Memoize<ImageSource>(aumid => ShellMediaAppLookup.Lookup(aumid)?.Icon);

    public WindowsNotificationAppCatalog(IRecentAppsTracker recentApps)
    {
        this.recentApps = recentApps ?? throw new ArgumentNullException(nameof(recentApps));
    }

    public IReadOnlyList<NotificationAppCandidate> LoadCandidates()
    {
        var entries = ReadRegistryNotificationSenders();
        var localAiKeys = DetectLocalAiFolders();
        var shortcuts = EnumerateStartMenuShortcuts();
        return NotificationSenderFilter.BuildCatalog(
            entries,
            recentApps.Current,
            localAiKeys,
            exeIconFor,
            shortcuts,
            appIdIconFor);
    }

    private static List<NotificationShortcutEntry> EnumerateStartMenuShortcuts()
    {
        var results = new List<NotificationShortcutEntry>();
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        ];

        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MaxRecursionDepth = 3,
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", enumOptions))
                {
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    if (string.IsNullOrWhiteSpace(name) || IsAuxiliaryShortcutName(name))
                    {
                        continue;
                    }

                    results.Add(new NotificationShortcutEntry(lnk, name));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort enrichment only.
            }
        }

        return results;
    }

    private static bool IsAuxiliaryShortcutName(string name) =>
        name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
        || name.Contains("readme", StringComparison.OrdinalIgnoreCase)
        || name.Contains("website", StringComparison.OrdinalIgnoreCase)
        || name.Contains("manual", StringComparison.OrdinalIgnoreCase);

    private static List<NotificationRegistryEntry> ReadRegistryNotificationSenders()
    {
        var seenAumids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<NotificationRegistryEntry>();

        CollectSubKeys(Registry.CurrentUser, NotificationsSettingsPath, seenAumids);
        CollectSubKeys(Registry.CurrentUser, UserAumidRootPath, seenAumids);

        foreach (var aumid in seenAumids)
        {
            if (!NotificationSenderFilter.ShouldInclude(aumid))
            {
                continue;
            }

            var (displayName, iconUri) = ReadAumidMetadata(aumid);
            entries.Add(new NotificationRegistryEntry(aumid, displayName, iconUri));
        }

        return entries;
    }

    private static void CollectSubKeys(RegistryKey hive, string subKeyPath, HashSet<string> sink)
    {
        try
        {
            using var key = hive.OpenSubKey(subKeyPath);
            if (key is null)
            {
                return;
            }

            foreach (var name in key.GetSubKeyNames())
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    sink.Add(name.Trim());
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Registry branch unavailable; keep going with whatever else was discovered.
        }
    }

    private static (string? DisplayName, string? IconUri) ReadAumidMetadata(string aumid)
    {
        var (name, icon) = ReadMetadataFromKey(Registry.CurrentUser, $@"{UserAumidRootPath}\{aumid}");
        if (name is null || icon is null)
        {
            var (lmName, lmIcon) = ReadMetadataFromKey(Registry.LocalMachine, $@"{UserAumidRootPath}\{aumid}");
            name ??= lmName;
            icon ??= lmIcon;
        }

        if (name is null || icon is null)
        {
            var (notifName, notifIcon) = ReadMetadataFromKey(Registry.CurrentUser, $@"{NotificationsSettingsPath}\{aumid}");
            name ??= notifName;
            icon ??= notifIcon;
        }

        return (name, icon);
    }

    private static (string? DisplayName, string? IconUri) ReadMetadataFromKey(RegistryKey hive, string subKeyPath)
    {
        try
        {
            using var key = hive.OpenSubKey(subKeyPath);
            if (key is null)
            {
                return (null, null);
            }

            var displayName = key.GetValue("DisplayName") as string;
            var iconUri = key.GetValue("IconUri") as string;
            return (displayName, iconUri);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return (null, null);
        }
    }

    private static List<string> DetectLocalAiFolders()
    {
        var found = new List<string>();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            return found;
        }

        if (Directory.Exists(Path.Combine(userProfile, ".claude")))
        {
            found.Add("claude");
        }

        if (Directory.Exists(Path.Combine(userProfile, ".gemini")))
        {
            found.Add("antigravity");
        }

        return found;
    }

    public static ImageSource? TryLoadIconFromPath(string? pathOrUri)
    {
        if (string.IsNullOrWhiteSpace(pathOrUri))
        {
            return null;
        }

        var cleaned = pathOrUri.Trim().Trim('"');
        if (cleaned.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[8..].Replace('/', '\\');
        }

        if (!File.Exists(cleaned))
        {
            return null;
        }

        var ext = Path.GetExtension(cleaned);
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return IconProvider.GetIcon(cleaned);
            }
            catch (Exception ex) when (ex is Win32Exception or ExternalException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ico", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 48;
                image.UriSource = new Uri(cleaned, UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or IOException or UriFormatException)
            {
                return null;
            }
        }

        return null;
    }
}
