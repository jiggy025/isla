using Isla.Interop;

namespace Isla.Tests;

public sealed class SparsePackageSetupTests : IDisposable
{
    private sealed class FakeRegistry : IPackageRegistry
    {
        public bool Registered { get; set; }
        public List<string> Calls { get; } = [];

        public bool IsRegistered() => Registered;

        public void Register(string msixPath, string externalLocation)
        {
            Calls.Add($"register {Path.GetFileName(msixPath)} at {externalLocation}");
            Registered = true;
        }

        public void Unregister()
        {
            Calls.Add("unregister");
            Registered = false;
        }
    }

    private readonly string appDir = Path.Combine(Path.GetTempPath(), "IslaSparseTests_" + Guid.NewGuid().ToString("N"));
    private readonly FakeRegistry registry = new();

    public SparsePackageSetupTests() => Directory.CreateDirectory(appDir);

    public void Dispose() => Directory.Delete(appDir, recursive: true);

    private void ShipMsix() => File.WriteAllText(Path.Combine(appDir, SparsePackageSetup.MsixFileName), "x");

    [Fact]
    public void Install_registers_the_shipped_package_at_the_app_folder()
    {
        ShipMsix();

        Assert.True(SparsePackageSetup.Install(appDir, registry));

        Assert.Equal([$"register {SparsePackageSetup.MsixFileName} at {appDir}"], registry.Calls);
    }

    [Fact]
    public void Install_replaces_an_existing_registration_so_it_points_at_this_folder()
    {
        ShipMsix();
        registry.Registered = true; // e.g. an old dev registration against bin\Release

        SparsePackageSetup.Install(appDir, registry);

        Assert.Equal(["unregister", $"register {SparsePackageSetup.MsixFileName} at {appDir}"], registry.Calls);
    }

    [Fact]
    public void Install_does_nothing_when_the_build_ships_no_package()
    {
        Assert.False(SparsePackageSetup.Install(appDir, registry));
        Assert.Empty(registry.Calls);
    }

    [Fact]
    public void Repair_registers_only_when_identity_and_registration_are_both_missing()
    {
        ShipMsix();

        Assert.False(SparsePackageSetup.Repair(hasIdentity: true, appDir, registry));
        registry.Registered = true;
        Assert.False(SparsePackageSetup.Repair(hasIdentity: false, appDir, registry));
        Assert.Empty(registry.Calls);

        registry.Registered = false;
        Assert.True(SparsePackageSetup.Repair(hasIdentity: false, appDir, registry));
        Assert.Equal([$"register {SparsePackageSetup.MsixFileName} at {appDir}"], registry.Calls);
    }

    [Fact]
    public void Repair_does_nothing_without_a_shipped_package()
    {
        Assert.False(SparsePackageSetup.Repair(hasIdentity: false, appDir, registry));
        Assert.Empty(registry.Calls);
    }

    [Fact]
    public void Remove_unregisters_only_when_registered()
    {
        SparsePackageSetup.Remove(registry);
        Assert.Empty(registry.Calls);

        registry.Registered = true;
        SparsePackageSetup.Remove(registry);
        Assert.Equal(["unregister"], registry.Calls);
    }
}
