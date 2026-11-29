using System.Net.Http;
using Isla.Updates;

namespace Isla.Tests;

public class AppUpdateServiceTests
{
    [Fact]
    public async Task Store_packaged_build_disables_self_updates()
    {
        var checkedCount = 0;
        var svc = new AppUpdateService(
            currentVersion: "1.0.0",
            hasPackageIdentity: true,
            isVelopackInstalled: true,
            checkForUpdateAsync: () => { checkedCount++; return Task.FromResult<string?>(null); },
            downloadUpdateAsync: () => Task.CompletedTask,
            applyAndRestart: () => { });

        Assert.False(svc.IsUpdateSupported);
        Assert.Equal(UpdateState.ManagedByStore, svc.State);
        Assert.Contains("Microsoft Store", svc.StatusText);

        await svc.CheckAndDownloadAsync();
        Assert.Equal(0, checkedCount);
    }

    [Fact]
    public async Task Dev_or_portable_build_skips_velopack_checks()
    {
        var checkedCount = 0;
        var svc = new AppUpdateService(
            currentVersion: "1.0.0",
            hasPackageIdentity: false,
            isVelopackInstalled: false,
            checkForUpdateAsync: () => { checkedCount++; return Task.FromResult<string?>(null); },
            downloadUpdateAsync: () => Task.CompletedTask,
            applyAndRestart: () => { });

        Assert.False(svc.IsUpdateSupported);
        Assert.Equal(UpdateState.Unsupported, svc.State);

        await svc.CheckAndDownloadAsync();
        Assert.Equal(0, checkedCount);
    }

    [Fact]
    public async Task Installed_build_checks_downloads_and_restarts_when_newer_version_found()
    {
        var downloaded = false;
        var restarted = false;

        var svc = new AppUpdateService(
            currentVersion: "1.0.0",
            hasPackageIdentity: false,
            isVelopackInstalled: true,
            checkForUpdateAsync: () => Task.FromResult<string?>("1.1.0"),
            downloadUpdateAsync: () => { downloaded = true; return Task.CompletedTask; },
            applyAndRestart: () => restarted = true);

        Assert.True(svc.IsUpdateSupported);
        Assert.Equal(UpdateState.Idle, svc.State);

        await svc.CheckAndDownloadAsync();

        Assert.True(downloaded);
        Assert.Equal(UpdateState.UpdateReady, svc.State);
        Assert.Equal("1.1.0", svc.AvailableVersion);
        Assert.Contains("1.1.0", svc.StatusText);

        svc.ApplyAndRestart();
        Assert.True(restarted);
    }

    [Fact]
    public async Task Installed_build_reports_up_to_date_and_handles_errors_gracefully()
    {
        var upToDateSvc = new AppUpdateService(
            currentVersion: "1.0.0",
            hasPackageIdentity: false,
            isVelopackInstalled: true,
            checkForUpdateAsync: () => Task.FromResult<string?>(null),
            downloadUpdateAsync: () => Task.CompletedTask,
            applyAndRestart: () => { });

        await upToDateSvc.CheckAndDownloadAsync();
        Assert.Equal(UpdateState.UpToDate, upToDateSvc.State);

        var failingSvc = new AppUpdateService(
            currentVersion: "1.0.0",
            hasPackageIdentity: false,
            isVelopackInstalled: true,
            checkForUpdateAsync: () => throw new HttpRequestException("offline"),
            downloadUpdateAsync: () => Task.CompletedTask,
            applyAndRestart: () => { });

        await failingSvc.CheckAndDownloadAsync();
        Assert.Equal(UpdateState.Failed, failingSvc.State);
    }
}
