using System.Text;

namespace Isla;

/// <summary>
/// Atomic write: the new text goes to a temporary file first, which is then swapped in
/// for the real one. If Isla or the PC dies mid-write, the old file is still whole, never
/// half-written (a half-written settings.json would otherwise reset every setting).
/// <para>
/// An existing file is swapped with <see cref="File.Replace(string, string, string?)"/>,
/// which keeps its permissions and attributes. A symlinked file (some people link their
/// ~/.claude/settings.json to a dotfiles folder) is written through the link instead, so
/// the link isn't replaced by a plain file.
/// </para>
/// Throws like <see cref="File.WriteAllText(string, string)"/>; callers keep their own error handling.
/// </summary>
public static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteAllText(string path, string contents, Encoding? encoding = null)
    {
        encoding ??= Utf8NoBom;

        var existing = new FileInfo(path);
        if (existing.Exists && existing.LinkTarget is not null)
        {
            File.WriteAllText(path, contents, encoding); // keep the link
            return;
        }

        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, contents, encoding);
            if (existing.Exists)
            {
                File.Replace(temp, path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        catch
        {
            TryDelete(temp); // don't leave a stray settings.json.tmp behind
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
