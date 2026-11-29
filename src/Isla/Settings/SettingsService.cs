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

    public AppSettings Load()
    {
        if (!File.Exists(FilePath))
        {
            var defaults = new AppSettings();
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
            return new AppSettings();
        }

        try
        {
            return Normalize(JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings());
        }
        catch (JsonException)
        {
            TryIo(() => File.Copy(FilePath, FilePath + ".bak", overwrite: true));
            var defaults = new AppSettings();
            Save(defaults);
            return defaults;
        }
    }

    /// <summary>Never throws: a failed save just means the file isn't updated.</summary>
    public void Save(AppSettings settings) => TryIo(() =>
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
    });

    /// <summary>
    /// System.Text.Json ignores C# nullable annotations, so valid JSON like
    /// <c>"LauncherItems": null</c> arrives as null. Clean those up here, once,
    /// so the rest of the app can trust the types.
    /// </summary>
    private static AppSettings Normalize(AppSettings s)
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

        s.Widgets = NormalizeWidgets(s.Widgets);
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
    /// widget that's missing (enabled), and guarantees at least one is shown.
    /// </summary>
    private static List<WidgetSetting> NormalizeWidgets(List<WidgetSetting>? input)
    {
        var result = new List<WidgetSetting>();
        foreach (var w in input ?? [])
        {
            if (w is not null && WidgetIds.DefaultOrder.Contains(w.Id) && result.All(r => r.Id != w.Id))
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

    private static AiLimitsSettings NormalizeAiLimits(AiLimitsSettings? input)
    {
        var a = input ?? new AiLimitsSettings();
        a.ClaudeDailyTokens = Math.Clamp(a.ClaudeDailyTokens, 100_000L, 500_000_000L);
        a.ClaudeWeeklyTokens = Math.Clamp(a.ClaudeWeeklyTokens, 100_000L, 2_000_000_000L);
        a.AntigravityDailyTurns = Math.Clamp(a.AntigravityDailyTurns, 1, 5_000);
        a.AntigravityWeeklyTurns = Math.Clamp(a.AntigravityWeeklyTurns, 1, 20_000);

        var custom = new List<CustomAiLimitSetting>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "claude", "codex", "antigravity" };
        foreach (var entry in a.CustomAgents ?? [])
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Key))
            {
                continue;
            }
            var key = AppTileMatcher.CanonicalKey(entry.Key, null, null);
            if (key.Length == 0 || !seen.Add(key))
            {
                continue;
            }
            var displayName = string.IsNullOrWhiteSpace(entry.DisplayName)
                ? char.ToUpperInvariant(key[0]) + key[1..]
                : entry.DisplayName.Trim();
            custom.Add(new CustomAiLimitSetting
            {
                Key = key,
                DisplayName = displayName,
                DailyTurns = Math.Clamp(entry.DailyTurns, 1, 5_000),
                WeeklyTurns = Math.Clamp(entry.WeeklyTurns, 1, 20_000),
            });
        }
        a.CustomAgents = custom;
        return a;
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
