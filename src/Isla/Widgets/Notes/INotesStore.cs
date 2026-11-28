namespace Isla.Widgets.Notes;

/// <summary>Where the scratchpad text lives. An interface so tests can use a spy.</summary>
public interface INotesStore
{
    string Load();

    /// <summary>May throw IOException / UnauthorizedAccessException; the caller retries later.</summary>
    void Save(string text);
}

/// <summary>Stores the note in %APPDATA%\Isla\notes.txt.</summary>
public sealed class FileNotesStore : INotesStore
{
    private readonly string folder;

    public FileNotesStore(string folder) => this.folder = folder;

    private string FilePath => Path.Combine(folder, "notes.txt");

    public string Load()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    public void Save(string text)
    {
        Directory.CreateDirectory(folder);

        // Atomic write: write a temp file, then swap it in. If Isla or the PC
        // dies mid-write, the old notes.txt is still whole (never half-written).
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, FilePath, overwrite: true);
    }
}
