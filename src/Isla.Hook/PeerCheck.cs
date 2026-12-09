namespace Isla.Hook;

/// <summary>
/// Decides whether the process at the other end of Isla's pipe is the real Isla, so another
/// local program can't fake an approval by hosting the pipe name.
/// </summary>
public static class PeerCheck
{
    private const string IslaExeFileName = "Isla.exe";

    public static bool IsTrustedIsla(string? serverExePath, string hookDirectory, string localAppData)
    {
        if (string.IsNullOrWhiteSpace(serverExePath))
        {
            return false;
        }

        string full;
        try
        {
            // GetFullPath collapses ".." so Isla\..\Evil\Isla.exe can't pass the prefix check.
            full = Path.GetFullPath(serverExePath);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (!Path.GetFileName(full).Equals(IslaExeFileName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string dir = Path.GetDirectoryName(full) ?? "";

        if (!string.IsNullOrWhiteSpace(hookDirectory) && SameDirectory(dir, hookDirectory))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(localAppData, "Isla")));
            return dir.Equals(root, StringComparison.OrdinalIgnoreCase)
                || dir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool SameDirectory(string a, string b)
        => Path.TrimEndingDirectorySeparator(a).Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
