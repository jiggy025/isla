namespace Isla;

/// <summary>
/// Appends unexpected errors to %APPDATA%\Isla\error.log so a crash-that-didn't-
/// crash still leaves a trace you can read. Never throws itself: a logger that
/// can crash the app would defeat the purpose.
/// <para>
/// The file is capped: past <see cref="MaxBytes"/> it is renamed to error.old.log
/// (replacing the previous one) and a fresh error.log starts, so at most ~2 MB is
/// ever kept. Writes are serialized with a lock because services log from
/// background threads, and two simultaneous appends would otherwise collide.
/// </para>
/// </summary>
public sealed class ErrorLog
{
    /// <summary>Size at which error.log rolls over to error.old.log.</summary>
    public const long MaxBytes = 1024 * 1024;

    // Static: every ErrorLog instance writing the same file shares one lock.
    private static readonly object WriteLock = new();

    private readonly string folder;

    public ErrorLog(string folder) => this.folder = folder;

    public void Append(Exception ex)
    {
        try
        {
            var entry =
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}{Environment.NewLine}";

            lock (WriteLock)
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "error.log");
                var file = new FileInfo(path);
                if (file.Exists && file.Length >= MaxBytes)
                {
                    File.Move(path, Path.Combine(folder, "error.old.log"), overwrite: true);
                }
                File.AppendAllText(path, entry);
            }
        }
        catch
        {
            // Nowhere left to report to; swallow on purpose.
        }
    }
}
