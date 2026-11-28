using System.Text.Json;
using System.Text.Json.Serialization;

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

        var json = File.ReadAllText(FilePath);
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch (JsonException)
        {
            File.Copy(FilePath, FilePath + ".bak", overwrite: true);
            var defaults = new AppSettings();
            Save(defaults);
            return defaults;
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
    }
}
