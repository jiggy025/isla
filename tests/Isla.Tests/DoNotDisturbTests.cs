using Isla.Widgets.Inbox;
using Isla.Widgets.Launcher;

namespace Isla.Tests;

public sealed class DoNotDisturbTests : IDisposable
{
    private readonly string tempDir =
        Path.Combine(Path.GetTempPath(), "IslaTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class SpyLauncher : IProcessLauncher
    {
        public List<(string Target, string? Args)> Started { get; } = [];
        public void Start(string target, string? arguments) => Started.Add((target, arguments));
    }

    private sealed class ThrowingLauncher : IProcessLauncher
    {
        public void Start(string target, string? arguments) => throw new InvalidOperationException("launch failed");
    }

    private static NotificationItem Item(uint id, string title = "Title") =>
        new(id, "App", "Pkg!App", title, "Body", DateTimeOffset.UtcNow, null);

    [Fact]
    public void DoNotDisturbRules_interprets_wnf_status_and_profile()
    {
        Assert.False(DoNotDisturbRules.IsActive(0, 4, 0));
        Assert.True(DoNotDisturbRules.IsActive(0, 4, 1));
        Assert.True(DoNotDisturbRules.IsActive(0, 4, 2));
        Assert.True(DoNotDisturbRules.IsActive(0, 8, 1));

        // Non-zero NTSTATUS must always return false, even if buffer has a non-zero value.
        Assert.False(DoNotDisturbRules.IsActive(1, 4, 1));
        Assert.False(DoNotDisturbRules.IsActive(-1, 4, 2));
        Assert.False(DoNotDisturbRules.IsActive(unchecked((int)0xC0000034), 4, 1));

        // Fewer than 4 bytes written (e.g. uninitialized WNF state returning STATUS_SUCCESS with size 0).
        Assert.False(DoNotDisturbRules.IsActive(0, 0, 1));
        Assert.False(DoNotDisturbRules.IsActive(0, 3, 2));
    }

    [Fact]
    public void WindowsDoNotDisturbProvider_queries_without_throwing()
    {
        var provider = new WindowsDoNotDisturbProvider();

        var ex = Record.Exception(() => _ = provider.IsDoNotDisturbActive());

        Assert.Null(ex);
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore_8wekyb3d8bbwe!App", @"shell:AppsFolder\Microsoft.WindowsStore_8wekyb3d8bbwe!App")]
    [InlineData("com.squirrel.AnthropicClaude.claude", @"shell:AppsFolder\com.squirrel.AnthropicClaude.claude")]
    [InlineData("Autodesk Installer", @"shell:AppsFolder\Autodesk Installer")]
    public void BuildShellTarget_validates_aumid_valid(string aumid, string expected)
    {
        Assert.Equal(expected, NotificationAppLauncher.BuildShellTarget(aumid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("Microsoft.Store\"!App")]
    [InlineData("Microsoft.Store\n!App")]
    [InlineData("Microsoft.Store\r!App")]
    [InlineData("Microsoft.Store\0!App")]
    [InlineData("Microsoft.Store\u0007!App")]
    [InlineData("..")]
    [InlineData("..\\App")]
    [InlineData("Microsoft..Store!App")]
    public void BuildShellTarget_validates_aumid_invalid(string? aumid)
    {
        Assert.Null(NotificationAppLauncher.BuildShellTarget(aumid));
    }

    [Fact]
    public async Task WindowsNotificationSource_returns_needs_identity_when_unpackaged()
    {
        var launcher = new SpyLauncher();
        var log = new ErrorLog(tempDir);

        using var source = await WindowsNotificationSource.CreateAsync(launcher, log);

        Assert.Equal(NotificationAccessStatus.NeedsIdentity, source.AccessStatus);
        Assert.Empty(source.Current);
        Assert.False(File.Exists(Path.Combine(tempDir, "error.log")));

        await source.RequestAccessAsync();
        source.Dismiss(42);

        Assert.Equal(NotificationAccessStatus.NeedsIdentity, source.AccessStatus);
        Assert.False(File.Exists(Path.Combine(tempDir, "error.log")));
    }

    [Fact]
    public async Task WindowsNotificationSource_CreateUnstarted_returns_needs_identity_without_blocking_or_logging()
    {
        var launcher = new SpyLauncher();
        var log = new ErrorLog(tempDir);

        using var source = WindowsNotificationSource.CreateUnstarted(launcher, log);

        Assert.Equal(NotificationAccessStatus.NeedsIdentity, source.AccessStatus);
        Assert.Empty(source.Current);
        Assert.False(File.Exists(Path.Combine(tempDir, "error.log")));

        await source.RequestAccessAsync();
        Assert.Equal(NotificationAccessStatus.NeedsIdentity, source.AccessStatus);
        Assert.False(File.Exists(Path.Combine(tempDir, "error.log")));
    }

    [Fact]
    public void WindowsNotificationSource_OpenApp_after_dispose_is_noop()
    {
        var spy = new SpyLauncher();
        var log = new ErrorLog(tempDir);
        var source = WindowsNotificationSource.CreateUnstarted(spy, log);

        source.Dispose();
        source.OpenApp("Microsoft.WindowsStore_8wekyb3d8bbwe!App");

        Assert.Empty(spy.Started);
    }

    [Theory]
    [InlineData("  Discord  ", "com.squirrel.Discord.Discord", "Discord")]
    [InlineData("", "Spotify.exe", "Spotify")]
    [InlineData("", "", "Notification")]
    [InlineData("   ", "   ", "Notification")]
    [InlineData(null, null, "Notification")]
    [InlineData("", "Pkg!", "Notification")]
    public void ResolveAppName_falls_back_to_aumid_then_Notification(string? displayName, string? aumid, string expected)
    {
        Assert.Equal(expected, WindowsNotificationSource.ResolveAppName(displayName, aumid));
    }

    [Fact]
    public async Task OpenApp_validates_aumid_launches_explorer_and_logs_failures()
    {
        var spy = new SpyLauncher();
        var log = new ErrorLog(tempDir);
        using var source = await WindowsNotificationSource.CreateAsync(spy, log);

        source.OpenApp("Microsoft.WindowsStore_8wekyb3d8bbwe!App");
        source.OpenApp("Autodesk Installer");
        source.OpenApp("bad\"aumid");
        source.OpenApp("../escape");

        Assert.Equal(
            [
                ("explorer.exe", (string?)@"shell:AppsFolder\Microsoft.WindowsStore_8wekyb3d8bbwe!App"),
                ("explorer.exe", (string?)"\"shell:AppsFolder\\Autodesk Installer\""),
            ],
            spy.Started);

        using var failingSource = await WindowsNotificationSource.CreateAsync(new ThrowingLauncher(), log);
        failingSource.OpenApp("Microsoft.WindowsStore_8wekyb3d8bbwe!App");

        Assert.True(File.Exists(Path.Combine(tempDir, "error.log")));
    }

    [Fact]
    public void ExtractText_uses_first_non_blank_line_as_title_and_joins_rest_for_body()
    {
        var (title, body) = WindowsNotificationSource.ExtractText(["   ", "Build succeeded", "Isla", "0 warnings\nAll green"]);

        Assert.Equal("Build succeeded", title);
        Assert.Equal("Isla 0 warnings All green", body);
    }

    [Fact]
    public void ExtractText_handles_empty_or_single_line()
    {
        Assert.Equal(("", ""), WindowsNotificationSource.ExtractText(["", "  \t  ", null]));
        Assert.Equal(("Only title", ""), WindowsNotificationSource.ExtractText(["  Only title  "]));
    }

    [Fact]
    public void DiffKnownIds_suppresses_initial_backlog_emits_new_and_prunes_removed()
    {
        var known = new HashSet<uint>();

        // Initial load: populates known without emitting Added items.
        var initialAdded = WindowsNotificationSource.DiffKnownIds(known, [Item(1), Item(2)], emitAdded: false);
        Assert.Empty(initialAdded);
        Assert.Equal([1u, 2u], known.OrderBy(x => x).ToArray());

        // Subsequent refresh: 1 kept, 2 removed, 3 added -> only 3 emitted, 2 pruned.
        var secondAdded = WindowsNotificationSource.DiffKnownIds(known, [Item(1), Item(3)], emitAdded: true);
        Assert.Equal([3u], secondAdded.Select(i => i.Id).ToArray());
        Assert.Equal([1u, 3u], known.OrderBy(x => x).ToArray());

        // Re-used ID 2 appears again later -> treated as new because it was pruned.
        var thirdAdded = WindowsNotificationSource.DiffKnownIds(known, [Item(1), Item(2), Item(3)], emitAdded: true);
        Assert.Equal([2u], thirdAdded.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void ApplyStateTransition_preserves_startup_suppression_and_current_on_transient_null_snapshot()
    {
        var known = new HashSet<uint>();
        bool hasInitialSnapshot = false;
        NotificationAccessStatus status = NotificationAccessStatus.Unavailable;
        IReadOnlyList<NotificationItem> current = Array.Empty<NotificationItem>();

        // 1. Initial RequestAccessAsync succeeds for Allowed, but GetNotificationsAsync fails transiently (snapshot == null).
        var onTransientInit = WindowsNotificationSource.ApplyStateTransition(
            known, ref hasInitialSnapshot, ref status, ref current,
            NotificationAccessStatus.Allowed, snapshot: null, emitAdded: false);

        Assert.Equal(NotificationAccessStatus.Allowed, status);
        Assert.False(hasInitialSnapshot);
        Assert.Empty(onTransientInit);
        Assert.Empty(known);
        Assert.Empty(current);

        // 2. First NotificationChanged refresh succeeds with startup backlog [1, 2]:
        // must seed knownIds quietly WITHOUT emitting Added peeks.
        NotificationItem[] backlog = [Item(1), Item(2)];
        var onFirstRealSnapshot = WindowsNotificationSource.ApplyStateTransition(
            known, ref hasInitialSnapshot, ref status, ref current,
            NotificationAccessStatus.Allowed, backlog, emitAdded: true);

        Assert.True(hasInitialSnapshot);
        Assert.Empty(onFirstRealSnapshot);
        Assert.Equal([1u, 2u], known.OrderBy(x => x).ToArray());
        Assert.Equal([1u, 2u], current.Select(i => i.Id).ToArray());

        // 3. A retry RequestAccessAsync hits a transient read failure (snapshot == null):
        // must keep existing Current, knownIds, and hasInitialSnapshot intact.
        var onTransientRetry = WindowsNotificationSource.ApplyStateTransition(
            known, ref hasInitialSnapshot, ref status, ref current,
            NotificationAccessStatus.Allowed, snapshot: null, emitAdded: false);

        Assert.True(hasInitialSnapshot);
        Assert.Empty(onTransientRetry);
        Assert.Equal([1u, 2u], known.OrderBy(x => x).ToArray());
        Assert.Equal([1u, 2u], current.Select(i => i.Id).ToArray());

        // 4. Subsequent refresh adds notification 3: only 3 is emitted.
        var onNewNotification = WindowsNotificationSource.ApplyStateTransition(
            known, ref hasInitialSnapshot, ref status, ref current,
            NotificationAccessStatus.Allowed, [Item(1), Item(2), Item(3)], emitAdded: true);

        Assert.Equal([3u], onNewNotification.Select(i => i.Id).ToArray());

        // 5. Revoking access resets state cleanly.
        var onDenied = WindowsNotificationSource.ApplyStateTransition(
            known, ref hasInitialSnapshot, ref status, ref current,
            NotificationAccessStatus.Denied, Array.Empty<NotificationItem>(), emitAdded: false);

        Assert.Equal(NotificationAccessStatus.Denied, status);
        Assert.False(hasInitialSnapshot);
        Assert.Empty(onDenied);
        Assert.Empty(known);
        Assert.Empty(current);
    }
}
