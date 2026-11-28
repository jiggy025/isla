using static Isla.Interop.NativeMethods;

namespace Isla.Interop;

/// <summary>
/// Checks whether the current process runs with MSIX package identity
/// (for example via sparse package registration).
/// </summary>
public static class PackageIdentity
{
    public static bool HasIdentity
    {
        get
        {
            try
            {
                uint length = 0;
                var result = GetCurrentPackageFullName(ref length, null);
                return result is ERROR_SUCCESS or ERROR_INSUFFICIENT_BUFFER;
            }
            catch
            {
                return false;
            }
        }
    }
}
