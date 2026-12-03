using System.Text.Json;

namespace Isla.Widgets.Shelf;

/// <summary>Persistence abstraction for stashed File Drop Shelf paths.</summary>
public interface IShelfStore
{
    IReadOnlyList<string> Load();
    void Save(IReadOnlyList<string> paths);
}

/// <summary>Stores stashed File Drop Shelf paths in <c>%APPDATA%\Isla\shelf.json</c>. Never throws.</summary>
public sealed class FileShelfStore(string folder) : IShelfStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string FilePath => Path.Combine(folder, "shelf.json");

    public IReadOnlyList<string> Load()
    {
        if (!File.Exists(FilePath))
        {
            return [];
        }

        try
        {
            var json = File.ReadAllText(FilePath);
            var list = JsonSerializer.Deserialize<List<string>>(json, JsonOptions);
            return list?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public void Save(IReadOnlyList<string> paths)
    {
        try
        {
            Directory.CreateDirectory(folder);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(paths, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
