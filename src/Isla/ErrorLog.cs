namespace Isla;

/// <summary>
/// Appends unexpected errors to %APPDATA%\Isla\error.log so a crash-that-didn't-
/// crash still leaves a trace you can read. Never throws itself: a logger that
/// can crash the app would defeat the purpose.
/// </summary>
public sealed class ErrorLog
{
    private readonly string folder;

    public ErrorLog(string folder) => this.folder = folder;

    public void Append(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(
                Path.Combine(folder, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Nowhere left to report to; swallow on purpose.
        }
    }
}
