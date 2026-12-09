using System.Text.Json;
using System.Text.Json.Serialization;
using Isla.Island;
using Isla.Widgets.General;

namespace Isla.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON. Never throws on a bad file:
/// a broken file is kept as settings.json.bak and defaults are used instead,
/// so a typo while hand-editing can't stop Isla from starting.
/// </summary>
public sealed class SettingsService
{
    public static string DefaultFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Isla");

    // Created once and reused: JsonSerializerOptions caches type metadata internally.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip, // allow // comments in hand-edited files
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }, // "Floating" instead of 1
    };

    private readonly string folder;

    public SettingsService(string folder) => this.folder = folder;

    public string FilePath => Path.Combine(folder, "settings.json");

    public AppSettings Load(IReadOnlyList<ModuleWidgetDescriptor>? moduleWidgets = null)
    {
        if (!File.Exists(FilePath))
        {
            var defaults = Normalize(new AppSettings(), moduleWidgets);
            Save(defaults);
            return defaults;
        }

        string json;
        try
        {
            json = File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Locked by an editor mid-save, or no permission: run on defaults
            // this time, but leave the user's file untouched.
            return Normalize(new AppSettings(), moduleWidgets);
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            if (!JsonHasProperty(json, nameof(AppSettings.OnboardingCompleted)))
            {
                // Existing settings.json from an earlier version: don't nag upgraders with first-run setup.
                loaded.OnboardingCompleted = true;
            }
            return Normalize(loaded, moduleWidgets);
        }
        catch (JsonException)
        {
            TryIo(() => File.Copy(FilePath, FilePath + ".bak", overwrite: true));
            var defaults = Normalize(new AppSettings(), moduleWidgets);
            Save(defaults);
            return defaults;
        }
    }

    /// <summary>Never throws: a failed save just means the file isn't updated.</summary>
    public void Save(AppSettings settings) => TryIo(() =>
    {
        Directory.CreateDirectory(folder);
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
    });

    /// <summary>
    /// System.Text.Json ignores C# nullable annotations, so valid JSON like
    /// <c>"LauncherItems": null</c> arrives as null. Clean those up here, once,
    /// so the rest of the app can trust the types.
    /// </summary>
    private static AppSettings Normalize(AppSettings s, IReadOnlyList<ModuleWidgetDescriptor>? moduleWidgets)
    {
        var items = new List<LauncherItem>();
        foreach (var item in s.LauncherItems ?? [])
        {
            if (item is null)
            {
                continue;
            }
            items.Add(new LauncherItem
            {
                Name = item.Name ?? "",
                Target = item.Target ?? "",
                Arguments = item.Arguments,
            });
        }

        var zones = new List<string>();
        foreach (var id in s.WorldClockTimeZoneIds ?? [])
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                zones.Add(id.Trim());
            }
        }

        s.LauncherItems = items;
        s.WorldClockTimeZoneIds = zones;

        // Hand-typed numbers like 0 or 999 would make a useless timer: keep them sane.
        var t = s.Timer ?? new TimerSettings();
        t.WorkMinutes = Math.Clamp(t.WorkMinutes, 1, 180);
        t.ShortBreakMinutes = Math.Clamp(t.ShortBreakMinutes, 1, 180);
        t.LongBreakMinutes = Math.Clamp(t.LongBreakMinutes, 1, 180);
        t.RoundsBeforeLongBreak = Math.Clamp(t.RoundsBeforeLongBreak, 1, 12);
        s.Timer = t;

        // Migration: files from before the AI Sessions page was merged into General have no
        // AiSessionAlerts. Carry over the old page toggle (off stays off), default on.
        // Must run before NormalizeWidgets, which drops the old "claude" page entry.
        s.AiSessionAlerts ??= s.Widgets?.FirstOrDefault(w => w?.Id == WidgetIds.Claude)?.Enabled ?? true;
        s.ApproveFromIsland ??= true;

        s.Widgets = NormalizeWidgets(s.Widgets, moduleWidgets);
        s.GeneralApps = NormalizeGeneralApps(s.GeneralApps);
        s.AiLimits = NormalizeAiLimits(s.AiLimits);
        s.HideAgainSeconds = Math.Clamp(s.HideAgainSeconds, 0, 60);
        if (s.FloatingCenterXDip is not { } fx || s.FloatingTopDip is not { } fy
            || !double.IsFinite(fx) || !double.IsFinite(fy)
            || fx < 0 || fy < 0)
        {
            s.FloatingCenterXDip = null;
            s.FloatingTopDip = null;
        }
        if (!ThemeColors.TryParseUsable(s.BackgroundColor, out _))
        {
            s.BackgroundColor = AppSettings.DefaultBackground;
        }
        if (s.TextColor is not null && !ThemeColors.TryParseUsable(s.TextColor, out _))
        {
            s.TextColor = null; // back to "automatic"
        }
        return s;
    }

    /// <summary>
    /// Keeps the user's order, drops unknown/duplicate/null entries, appends any
    /// built-in or registered module widget that's missing, and guarantees at least one is shown.
    /// </summary>
    private static List<WidgetSetting> NormalizeWidgets(
        List<WidgetSetting>? input,
        IReadOnlyList<ModuleWidgetDescriptor>? moduleWidgets)
    {
        var allowed = new HashSet<string>(WidgetIds.DefaultOrder, StringComparer.Ordinal);
        var validModules = new List<ModuleWidgetDescriptor>();
        if (moduleWidgets is not null)
        {
            foreach (var mod in moduleWidgets)
            {
                if (mod is not null && !string.IsNullOrWhiteSpace(mod.Id)
                    && !WidgetIds.Reserved.Contains(mod.Id) && allowed.Add(mod.Id))
                {
                    validModules.Add(mod);
                }
            }
        }

        var result = new List<WidgetSetting>();
        foreach (var w in input ?? [])
        {
            if (w is not null && allowed.Contains(w.Id) && result.All(r => r.Id != w.Id))
            {
                result.Add(new WidgetSetting { Id = w.Id, Enabled = w.Enabled });
            }
        }
        foreach (var id in WidgetIds.DefaultOrder)
        {
            if (result.All(r => r.Id != id))
            {
                result.Add(new WidgetSetting { Id = id });
            }
        }
        foreach (var mod in validModules)
        {
            if (result.All(r => r.Id != mod.Id))
            {
                result.Add(new WidgetSetting { Id = mod.Id, Enabled = mod.DefaultEnabled });
            }
        }
        if (!result.Any(r => r.Enabled))
        {
            result.First(r => r.Id == WidgetIds.Clock).Enabled = true;
        }
        return result;
    }

    /// <summary>
    /// Keeps the user's cherry-picked General Space order, canonicalizes keys,
    /// drops null/blank/duplicate entries, and caps at <see cref="AppSettings.MaxGeneralApps"/>.
    /// </summary>
    private static List<WatchedAppSetting> NormalizeGeneralApps(List<WatchedAppSetting>? input)
    {
        var result = new List<WatchedAppSetting>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in input ?? [])
        {
            if (entry is null || result.Count >= AppSettings.MaxGeneralApps)
            {
                continue;
            }

            var rawKey = (entry.Key ?? "").Trim();
            var displayName = (entry.DisplayName ?? "").Trim();
            var aumid = string.IsNullOrWhiteSpace(entry.AppUserModelId) ? null : entry.AppUserModelId.Trim();
            var exePath = string.IsNullOrWhiteSpace(entry.ExecutablePath) ? null : entry.ExecutablePath.Trim();
            var iconPath = string.IsNullOrWhiteSpace(entry.IconPath) ? null : entry.IconPath.Trim();

            if (rawKey.Length == 0 && displayName.Length == 0 && aumid is null && exePath is null)
            {
                continue;
            }

            var processName = exePath is not null ? Path.GetFileNameWithoutExtension(exePath) : null;
            var key = AppTileMatcher.CanonicalKey(
                rawKey.Length > 0 ? rawKey : displayName,
                aumid,
                processName);

            if (!seen.Add(key))
            {
                continue;
            }

            if (displayName.Length == 0)
            {
                displayName = AppTileMatcher.FriendlyName(null, null, rawKey.Length > 0 ? rawKey : key);
            }

            result.Add(new WatchedAppSetting
            {
                Key = key,
                DisplayName = displayName,
                AppUserModelId = aumid,
                ExecutablePath = exePath,
                IconPath = iconPath,
            });
        }

        return result;
    }

    private static AiLimitsSettings NormalizeAiLimits(AiLimitsSettings? input) =>
        input ?? new AiLimitsSettings();

    private static bool JsonHasProperty(string json, string propertyName)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (JsonException)
        {
        }
        return false;
    }

    private static void TryIo(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
