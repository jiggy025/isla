using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Isla.Interop;

namespace Isla.Tests;

public class PackageManifestTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static string RepoRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    private static string AppManifestPath() =>
        Path.Combine(RepoRoot(), "src", "Isla", "app.manifest");

    private static string PackageDir() =>
        Path.Combine(RepoRoot(), "src", "Isla.Package");

    private static string AppxManifestPath() =>
        Path.Combine(PackageDir(), "AppxManifest.xml");

    [Fact]
    public void App_manifest_and_appx_manifest_identities_match()
    {
        var appDoc = XDocument.Load(AppManifestPath());
        XNamespace asmNs = "urn:schemas-microsoft-com:asm.v1";
        XNamespace msixNs = "urn:schemas-microsoft-com:msix.v1";

        var assembly = appDoc.Root;
        Assert.NotNull(assembly);
        Assert.Equal(asmNs + "assembly", assembly.Name);

        var msix = assembly.Element(msixNs + "msix");
        Assert.NotNull(msix);

        var appPublisher = (string?)msix.Attribute("publisher");
        var appPackageName = (string?)msix.Attribute("packageName");
        var appApplicationId = (string?)msix.Attribute("applicationId");

        var appxDoc = XDocument.Load(AppxManifestPath());
        XNamespace appxNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";

        var package = appxDoc.Root;
        Assert.NotNull(package);
        Assert.Equal(appxNs + "Package", package.Name);

        var identity = package.Element(appxNs + "Identity");
        Assert.NotNull(identity);

        var appxPublisher = (string?)identity.Attribute("Publisher");
        var appxPackageName = (string?)identity.Attribute("Name");

        var application = package.Element(appxNs + "Applications")?.Element(appxNs + "Application");
        Assert.NotNull(application);
        var appxApplicationId = (string?)application.Attribute("Id");

        Assert.Equal("CN=Isla", appPublisher);
        Assert.Equal("Jiggy.Isla", appPackageName);
        Assert.Equal("Isla", appApplicationId);

        Assert.Equal(appPublisher, appxPublisher);
        Assert.Equal(appPackageName, appxPackageName);
        Assert.Equal(appApplicationId, appxApplicationId);
    }

    [Fact]
    public void Appx_manifest_declares_sparse_unvirtualized_and_notification_capabilities()
    {
        var appxDoc = XDocument.Load(AppxManifestPath());
        XNamespace appxNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace uapNs = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
        XNamespace uap3Ns = "http://schemas.microsoft.com/appx/manifest/uap/windows10/3";
        XNamespace uap10Ns = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10";
        XNamespace rescapNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";
        XNamespace desktop6Ns = "http://schemas.microsoft.com/appx/manifest/desktop/windows10/6";

        var package = appxDoc.Root!;
        var properties = package.Element(appxNs + "Properties");
        Assert.NotNull(properties);

        Assert.Equal("true", (string?)properties.Element(uap10Ns + "AllowExternalContent"));
        Assert.Equal("disabled", (string?)properties.Element(desktop6Ns + "RegistryWriteVirtualization"));
        Assert.Equal("disabled", (string?)properties.Element(desktop6Ns + "FileSystemWriteVirtualization"));

        var capabilities = package.Element(appxNs + "Capabilities");
        Assert.NotNull(capabilities);

        var rescapNames = capabilities.Elements(rescapNs + "Capability")
            .Select(e => (string?)e.Attribute("Name"))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("runFullTrust", rescapNames);
        Assert.Contains("unvirtualizedResources", rescapNames);

        var uap3Names = capabilities.Elements(uap3Ns + "Capability")
            .Select(e => (string?)e.Attribute("Name"))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("userNotificationListener", uap3Names);

        var storeLogo = (string?)properties.Element(appxNs + "Logo");
        var visualElements = package.Element(appxNs + "Applications")?
            .Element(appxNs + "Application")?
            .Element(uapNs + "VisualElements");
        Assert.NotNull(visualElements);

        var square150 = (string?)visualElements.Attribute("Square150x150Logo");
        var square44 = (string?)visualElements.Attribute("Square44x44Logo");

        string?[] assetRelativePaths = [storeLogo, square44, square150];
        Assert.Equal(3, assetRelativePaths.Length);

        foreach (var relativePath in assetRelativePaths)
        {
            Assert.False(string.IsNullOrWhiteSpace(relativePath));
            var fullPath = Path.Combine(PackageDir(), relativePath!.Replace('\\', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullPath), $"Missing asset: {fullPath}");

            var header = new byte[PngSignature.Length];
            using var stream = File.OpenRead(fullPath);
            var read = stream.Read(header, 0, header.Length);
            Assert.Equal(PngSignature.Length, read);
            Assert.Equal(PngSignature, header);
        }
    }

    [Fact]
    public void PackageIdentity_does_not_throw_when_unpackaged()
    {
        Assert.False(PackageIdentity.HasIdentity);
    }

    [Fact]
    public void Store_appx_manifest_is_self_contained_without_sparse_attributes_and_assets_exist()
    {
        var storeManifestPath = Path.Combine(PackageDir(), "AppxManifest.Store.xml");
        Assert.True(File.Exists(storeManifestPath), $"Missing Store manifest: {storeManifestPath}");

        var doc = XDocument.Load(storeManifestPath);
        XNamespace appxNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace uapNs = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
        XNamespace uap3Ns = "http://schemas.microsoft.com/appx/manifest/uap/windows10/3";
        XNamespace uap10Ns = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10";
        XNamespace rescapNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";

        var package = doc.Root!;
        var properties = package.Element(appxNs + "Properties");
        Assert.NotNull(properties);
        // Microsoft Store self-contained MSIX must NOT declare AllowExternalContent.
        Assert.Null(properties.Element(uap10Ns + "AllowExternalContent"));

        var capabilities = package.Element(appxNs + "Capabilities");
        Assert.NotNull(capabilities);
        var rescapNames = capabilities.Elements(rescapNs + "Capability")
            .Select(e => (string?)e.Attribute("Name"))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("runFullTrust", rescapNames);
        Assert.DoesNotContain("unvirtualizedResources", rescapNames);

        var uap3Names = capabilities.Elements(uap3Ns + "Capability")
            .Select(e => (string?)e.Attribute("Name"))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("userNotificationListener", uap3Names);

        var visual = package.Element(appxNs + "Applications")?.Element(appxNs + "Application")?.Element(uapNs + "VisualElements");
        Assert.NotNull(visual);
        foreach (var rel in new[] { (string?)properties.Element(appxNs + "Logo"), (string?)visual.Attribute("Square44x44Logo"), (string?)visual.Attribute("Square150x150Logo") })
        {
            Assert.False(string.IsNullOrWhiteSpace(rel));
            var full = Path.Combine(PackageDir(), rel!.Replace('\\', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full), $"Missing Store asset: {full}");
        }
    }

    [Fact]
    public void Application_ico_asset_exists_with_valid_ico_header()
    {
        var icoPath = Path.Combine(RepoRoot(), "src", "Isla", "Assets", "Isla.ico");
        Assert.True(File.Exists(icoPath), $"Missing icon: {icoPath}");

        var header = new byte[4];
        using var fs = File.OpenRead(icoPath);
        Assert.Equal(4, fs.Read(header, 0, 4));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x01, 0x00 }, header);
    }
}
