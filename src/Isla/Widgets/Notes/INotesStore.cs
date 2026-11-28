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

    // True when notes.txt existed but couldn't be read (e.g. locked by antivirus at
    // startup). Then the first save backs it up instead of silently replacing it.
    private bool loadFailed;

    public string Load()
    {
        try
        {
            loadFailed = false;
            return File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            loadFailed = true;
            return "";
        }
    }

    public void Save(string text)
    {
        Directory.CreateDirectory(folder);

        if (loadFailed && File.Exists(FilePath))
        {
            // Keep the notes we never managed to load. Throws if still locked,
            // which keeps the VM dirty and retries next second.
            File.Copy(FilePath, Path.Combine(folder, "notes.bak"), overwrite: true);
            loadFailed = false;
        }

        // Atomic write: write a temp file, then swap it in. If Isla or the PC
        // dies mid-write, the old notes.txt is still whole (never half-written).
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, FilePath, overwrite: true);
    }
}
