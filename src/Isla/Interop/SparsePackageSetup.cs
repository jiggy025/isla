using Windows.Management.Deployment;

namespace Isla.Interop;

/// <summary>
/// What Isla needs from Windows' package registry, so the decisions in
/// <see cref="SparsePackageSetup"/> can be tested without touching Windows (Adapter pattern).
/// </summary>
public interface IPackageRegistry
{
    bool IsRegistered();

    /// <summary>Registers the sparse package so the exe in <paramref name="externalLocation"/> gets identity.</summary>
    void Register(string msixPath, string externalLocation);

    void Unregister();
}

/// <summary>
/// Gives the installed Isla its package identity, which Windows requires before an app may
/// read notifications (the Inbox). The release ships a small signed "sparse" package
/// (<see cref="MsixFileName"/>) next to Isla.exe; registering it with the install folder as its
/// external location tells Windows "Isla.exe in this folder is the app Jiggy.Isla".
/// Identity applies to processes started after registration, so the installer hooks register
/// it before Velopack launches Isla, and startup repair covers the next launch.
/// </summary>
public static class SparsePackageSetup
{
    public const string PackageName = "Jiggy.Isla";
    public const string Publisher = "CN=Isla";
    public const string MsixFileName = "Isla.Identity.msix";

    /// <summary>
    /// After install or update: (re)register the shipped package for <paramref name="appDir"/>.
    /// An existing registration is replaced, since it may point at another folder (for example
    /// an old developer registration against bin\Release). False when the build ships no package.
    /// </summary>
    public static bool Install(string appDir, IPackageRegistry registry)
    {
        var msix = Path.Combine(appDir, MsixFileName);
        if (!File.Exists(msix))
        {
            return false;
        }

        if (registry.IsRegistered())
        {
            registry.Unregister();
        }

        registry.Register(msix, appDir);
        return true;
    }

    /// <summary>
    /// At startup: register only when this process has no identity AND nothing is registered,
    /// so a missing registration heals itself (taking effect the next time Isla starts) without
    /// re-registering on every launch.
    /// </summary>
    public static bool Repair(bool hasIdentity, string appDir, IPackageRegistry registry)
    {
        var msix = Path.Combine(appDir, MsixFileName);
        if (hasIdentity || !File.Exists(msix) || registry.IsRegistered())
        {
            return false;
        }

        registry.Register(msix, appDir);
        return true;
    }

    /// <summary>On uninstall: leave nothing registered behind.</summary>
    public static void Remove(IPackageRegistry registry)
    {
        if (registry.IsRegistered())
        {
            registry.Unregister();
        }
    }
}

/// <summary>The real registry: Windows' PackageManager, for the current user only.</summary>
public sealed class WindowsPackageRegistry : IPackageRegistry
{
    private readonly PackageManager manager = new();

    public bool IsRegistered() => FindOurs().Any();

    public void Register(string msixPath, string externalLocation)
    {
        var options = new AddPackageOptions { ExternalLocationUri = new Uri(externalLocation) };
        // Blocking wait: callers are installer hooks or a background task, never the UI thread.
        manager.AddPackageByUriAsync(new Uri(msixPath), options).AsTask().GetAwaiter().GetResult();
    }

    public void Unregister()
    {
        foreach (var package in FindOurs().ToList())
        {
            manager.RemovePackageAsync(package.Id.FullName).AsTask().GetAwaiter().GetResult();
        }
    }

    private IEnumerable<Windows.ApplicationModel.Package> FindOurs() =>
        // An empty user id means "the current user".
        manager.FindPackagesForUser(string.Empty, SparsePackageSetup.PackageName, SparsePackageSetup.Publisher);
}
