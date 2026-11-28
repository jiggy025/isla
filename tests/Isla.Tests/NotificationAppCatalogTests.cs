using System.Text;
using Isla.Hook;
using Isla.Widgets.General;

namespace Isla.Tests;

public sealed class NotificationAppCatalogTests : IDisposable
{
    private readonly string _tempDir;

    public NotificationAppCatalogTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-catalog-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Theory]
    [InlineData("Windows.SystemToast.SecurityAndMaintenance", false)]
    [InlineData("Windows.ActionCenter.QuickActions", false)]
    [InlineData("Windows.Defender.SecurityCenter", false)]
    [InlineData("windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", false)]
    [InlineData("Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy!App", false)]
    [InlineData("Microsoft.ScreenSketch_8wekyb3d8bbwe!App", false)]
    [InlineData("Microsoft.YourPhone_8wekyb3d8bbwe!App", false)]
    [InlineData("Microsoft.DesktopAppInstaller_8wekyb3d8bbwe!App", false)]
    [InlineData("Microsoft.WindowsFeedbackHub_8wekyb3d8bbwe!App", false)]
    [InlineData("Microsoft.WindowsStore_8wekyb3d8bbwe!App", false)]
    [InlineData("Microsoft.WSL", false)]
    [InlineData("Microsoft.SkyDrive.Desktop", false)]
    [InlineData("Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe!App", false)]
    [InlineData("NotifyIconGeneratedAumid_1234567890", false)]
    [InlineData("PlatformExperienceHelper", false)]
    [InlineData("Autodesk Installer", false)]
    [InlineData("Isla", false)]
    [InlineData("electron.app.Antigravity", true)]
    [InlineData("com.squirrel.AnthropicClaude.claude", true)]
    [InlineData("OpenAI.Codex_2p2nqsd0c76g0!App", true)]
    [InlineData("com.stablyai.orca", true)]
    [InlineData("OpenClaw.Companion", true)]
    [InlineData("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!https://www.facebook.com/", true)]
    [InlineData("Spotify.desktop.client", true)]
    [InlineData("ThunderbirdToast-D78BF5DD33499EC2", true)]
    public void NotificationSenderFilter_excludes_windows_system_senders_and_keeps_user_apps(string aumid, bool expected)
    {
        Assert.Equal(expected, NotificationSenderFilter.ShouldInclude(aumid));
    }

    [Fact]
    public void BuildCatalog_deduplicates_edge_web_push_merges_open_apps_and_marks_hook_capable_ais()
    {
        var registryEntries = new NotificationRegistryEntry[]
        {
            new("Windows.SystemToast.AutoPlay", "AutoPlay", null),
            new("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!https://www.facebook.com/", "Facebook", null),
            new("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!chrome-extension://abc/", "Extension", null),
            new("MSEdge", "Microsoft Edge", null),
            new("electron.app.Antigravity", "Antigravity", null),
            new("OpenAI.Codex_2p2nqsd0c76g0!App", "Codex", null),
            new("ThunderbirdToast-D78BF5DD33499EC2", null, null),
        };

        var openApps = new RecentAppInfo[]
        {
            new(100, @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "msedge", "Edge", "Edge", DateTimeOffset.UtcNow, null),
            new(200, @"C:\Discord\Discord.exe", "Discord", "Discord", "Discord", DateTimeOffset.UtcNow, null),
        };

        var catalog = NotificationSenderFilter.BuildCatalog(
            registryEntries,
            openApps,
            detectedLocalAiKeys: ["claude", "antigravity"]);

        // System toast excluded; Edge web push entries collapsed to ONE entry with open exe path.
        Assert.DoesNotContain(catalog, c => c.CanonicalKey == "autoplay");
        var edge = Assert.Single(catalog, c => c.CanonicalKey == "edge");
        Assert.Equal("MSEdge", edge.AppUserModelId);
        Assert.Equal(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", edge.ExecutablePath);
        Assert.False(edge.SupportsLiveHooks);
        Assert.Equal("Notifications", edge.SourceTag);

        // Antigravity & Claude marked as hook-capable AI apps (even though Claude wasn't in registryEntries).
        var antigravity = Assert.Single(catalog, c => c.CanonicalKey == "antigravity");
        Assert.True(antigravity.SupportsLiveHooks);
        Assert.Equal("AI hooks", antigravity.SourceTag);

        var claude = Assert.Single(catalog, c => c.CanonicalKey == "claude");
        Assert.True(claude.SupportsLiveHooks);
        Assert.Equal("Claude", claude.DisplayName);

        // Codex & Thunderbird included from notifications; Discord included from running apps.
        Assert.Single(catalog, c => c.CanonicalKey == "codex");
        var thunderbird = Assert.Single(catalog, c => c.CanonicalKey == "thunderbird");
        Assert.Equal("Thunderbird", thunderbird.DisplayName);
        var discord = Assert.Single(catalog, c => c.CanonicalKey == "discord");
        Assert.Equal("Running app", discord.SourceTag);
    }

    [Fact]
    public void FileAiHookController_connects_and_disconnects_claude_and_antigravity_with_backups()
    {
        var claudePath = Path.Combine(_tempDir, ".claude", "settings.json");
        var antigravityPath = Path.Combine(_tempDir, ".gemini", "config", "hooks.json");
        var hookExe = Path.Combine(_tempDir, "Isla.Hook.exe");
        File.WriteAllText(hookExe, "");

        Directory.CreateDirectory(Path.GetDirectoryName(claudePath)!);
        File.WriteAllText(claudePath, """{"model":"opus"}""", new UTF8Encoding(false));

        var controller = new FileAiHookController(claudePath, antigravityPath, () => hookExe);

        Assert.True(controller.SupportsHooks("claude"));
        Assert.True(controller.SupportsHooks("antigravity"));
        Assert.False(controller.SupportsHooks("edge"));
        Assert.False(controller.IsConnected("claude"));
        Assert.False(controller.IsConnected("antigravity"));

        // Connect Claude -> writes .bak and installs hooks.
        Assert.True(controller.Connect("claude", out var claudeErr));
        Assert.Null(claudeErr);
        Assert.True(controller.IsConnected("claude"));
        Assert.True(File.Exists(claudePath + ".bak"));
        Assert.True(ClaudeHooksMerger.IsInstalled(File.ReadAllText(claudePath)));

        // Connect Antigravity -> creates ~/.gemini/config/hooks.json and installs "isla" group.
        Assert.True(controller.Connect("antigravity", out var agErr));
        Assert.Null(agErr);
        Assert.True(controller.IsConnected("antigravity"));
        Assert.True(AntigravityHooksMerger.IsInstalled(File.ReadAllText(antigravityPath)));

        // Disconnect both -> removes hooks and writes .bak.
        Assert.True(controller.Disconnect("claude", out _));
        Assert.False(controller.IsConnected("claude"));
        Assert.Contains("\"opus\"", File.ReadAllText(claudePath));

        Assert.True(controller.Disconnect("antigravity", out _));
        Assert.False(controller.IsConnected("antigravity"));
        Assert.True(File.Exists(antigravityPath + ".bak"));
    }
}
