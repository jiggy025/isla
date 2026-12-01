using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using Isla.Interop;
using Velopack;
using Velopack.Sources;

namespace Isla.Updates;

public enum UpdateState
{
    Idle,
    Checking,
    Downloading,
    UpdateReady,
    UpToDate,
    ManagedByStore,
    Unsupported,
    Failed,
}

public interface IAppUpdateService : INotifyPropertyChanged
{
    string CurrentVersion { get; }
    bool IsUpdateSupported { get; }
    UpdateState State { get; }
    string? AvailableVersion { get; }
    string StatusText { get; }
    Task CheckAndDownloadAsync();
    void ApplyAndRestart();
}

/// <summary>
/// Manages silent background updates via Velopack (GitHub Releases) for standalone
/// <c>Isla-win-Setup.exe</c> installs, while automatically stepping aside when Isla
/// is managed by the Microsoft Store (MSIX) or running as a dev/portable build.
/// </summary>
public sealed class AppUpdateService : ObservableObject, IAppUpdateService
{
    public const string DefaultGitHubRepoUrl = "https://github.com/jiggy025/isla";

    private readonly Func<Task<string?>> checkForUpdateAsync;
    private readonly Func<Task> downloadUpdateAsync;
    private readonly Action applyAndRestart;
    private readonly ErrorLog? log;
    private int checkInFlight;

    public AppUpdateService(
        string currentVersion,
        bool hasPackageIdentity,
        bool isVelopackInstalled,
        Func<Task<string?>> checkForUpdateAsync,
        Func<Task> downloadUpdateAsync,
        Action applyAndRestart,
        ErrorLog? log = null)
    {
        CurrentVersion = string.IsNullOrWhiteSpace(currentVersion) ? "1.0.0" : currentVersion;
        this.checkForUpdateAsync = checkForUpdateAsync;
        this.downloadUpdateAsync = downloadUpdateAsync;
        this.applyAndRestart = applyAndRestart;
        this.log = log;

        if (hasPackageIdentity)
        {
            IsUpdateSupported = false;
            state = UpdateState.ManagedByStore;
            statusText = "Managed by Microsoft Store";
        }
        else if (!isVelopackInstalled)
        {
            IsUpdateSupported = false;
            state = UpdateState.Unsupported;
            statusText = "Portable / dev build";
        }
        else
        {
            IsUpdateSupported = true;
            state = UpdateState.Idle;
            statusText = "Automatic updates enabled";
        }
    }

    public static AppUpdateService CreateDefault(string githubRepoUrl = DefaultGitHubRepoUrl, ErrorLog? log = null)
    {
        var hasIdentity = PackageIdentity.HasIdentity;
        var fallbackVersion = ResolveAssemblyVersion();

        if (hasIdentity)
        {
            return new AppUpdateService(
                fallbackVersion,
                hasPackageIdentity: true,
                isVelopackInstalled: false,
                checkForUpdateAsync: () => Task.FromResult<string?>(null),
                downloadUpdateAsync: () => Task.CompletedTask,
                applyAndRestart: () => { },
                log: log);
        }

        try
        {
            var mgr = new UpdateManager(new GithubSource(githubRepoUrl, accessToken: null, prerelease: false));
            UpdateInfo? pending = null;
            var currentVer = mgr.CurrentVersion?.ToString() ?? fallbackVersion;

            return new AppUpdateService(
                currentVer,
                hasPackageIdentity: false,
                isVelopackInstalled: mgr.IsInstalled,
                checkForUpdateAsync: async () =>
                {
                    pending = await mgr.CheckForUpdatesAsync().ConfigureAwait(false);
                    return pending?.TargetFullRelease.Version.ToString();
                },
                downloadUpdateAsync: async () =>
                {
                    if (pending is not null)
                    {
                        await mgr.DownloadUpdatesAsync(pending).ConfigureAwait(false);
                    }
                },
                applyAndRestart: () =>
                {
                    if (pending is not null)
                    {
                        mgr.ApplyUpdatesAndRestart(pending);
                    }
                },
                log: log);
        }
        catch (Exception ex)
        {
            log?.Append(ex);
            return new AppUpdateService(
                fallbackVersion,
                hasPackageIdentity: false,
                isVelopackInstalled: false,
                checkForUpdateAsync: () => Task.FromResult<string?>(null),
                downloadUpdateAsync: () => Task.CompletedTask,
                applyAndRestart: () => { },
                log: log);
        }
    }

    public string CurrentVersion { get; }
    public bool IsUpdateSupported { get; }

    private UpdateState state;
    public UpdateState State { get => state; private set => SetProperty(ref state, value); }

    private string? availableVersion;
    public string? AvailableVersion { get => availableVersion; private set => SetProperty(ref availableVersion, value); }

    private string statusText;
    public string StatusText { get => statusText; private set => SetProperty(ref statusText, value); }

    public async Task CheckAndDownloadAsync()
    {
        if (!IsUpdateSupported || State == UpdateState.UpdateReady)
        {
            return;
        }

        if (Interlocked.Exchange(ref checkInFlight, 1) == 1)
        {
            return;
        }

        try
        {
            State = UpdateState.Checking;
            StatusText = "Checking for updates...";

            var nextVersion = await checkForUpdateAsync();
            if (string.IsNullOrWhiteSpace(nextVersion))
            {
                State = UpdateState.UpToDate;
                StatusText = "You're up to date";
                return;
            }

            AvailableVersion = nextVersion;
            State = UpdateState.Downloading;
            StatusText = $"Downloading v{nextVersion}...";

            await downloadUpdateAsync();

            State = UpdateState.UpdateReady;
            StatusText = $"v{nextVersion} ready — restart to update";
        }
        catch (Exception ex)
        {
            log?.Append(ex);
            State = UpdateState.Failed;
            StatusText = "Couldn't check for updates right now";
        }
        finally
        {
            Volatile.Write(ref checkInFlight, 0);
        }
    }

    public void ApplyAndRestart()
    {
        if (State != UpdateState.UpdateReady)
        {
            return;
        }

        applyAndRestart();
    }

    private static string ResolveAssemblyVersion()
    {
        var asm = typeof(AppUpdateService).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIdx = info.IndexOf('+');
            return plusIdx > 0 ? info[..plusIdx] : info;
        }

        return asm.GetName().Version?.ToString(3) ?? "1.0.0";
    }
}
