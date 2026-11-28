using System.Text.Json;
using System.Text.Json.Serialization;
using Isla.Island;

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
        s.HideAgainSeconds = Math.Clamp(s.HideAgainSeconds, 0, 60);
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
