using System.Collections.Concurrent;

namespace Isla;

/// <summary>
/// Memoization: wraps a slow lookup (e.g. asking the Windows shell for an app's icon) so each
/// key is looked up only once. Misses (null) are remembered too, so an app without an icon
/// isn't asked about again every time a list opens. Keys compare case-insensitively, like
/// Windows app ids and paths. Thread-safe.
/// </summary>
public static class LookupCache
{
    public static Func<string, T?> Memoize<T>(Func<string, T?> lookup) where T : class
    {
        var cache = new ConcurrentDictionary<string, T?>(StringComparer.OrdinalIgnoreCase);
        return key => cache.GetOrAdd(key, lookup);
    }
}
