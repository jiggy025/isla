using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    [Fact]
    public void BuildCatalog_replaces_edge_web_push_aumid_and_enriches_from_start_menu_shortcuts()
    {
        var registryEntries = new NotificationRegistryEntry[]
        {
            new("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!https://www.facebook.com/", "Facebook", null),
            new("ThunderbirdToast-D78BF5DD33499EC2", null, @"C:\Icons\tb.png"),
            new("Spotify.desktop.client", null, @"C:\Icons\spotify.png"),
            new("electron.app.Antigravity", null, null),
        };

        var shortcuts = new NotificationShortcutEntry[]
        {
            new(@"C:\StartMenu\Microsoft Edge.lnk", "Microsoft Edge"),
            new(@"C:\StartMenu\Mozilla Thunderbird.lnk", "Mozilla Thunderbird"),
            new(@"C:\StartMenu\Spotify.lnk", "Spotify"),
            new(@"C:\StartMenu\Antigravity.lnk", "Antigravity"),
            new(@"C:\StartMenu\Random Uninstaller.lnk", "Random Uninstaller"),
        };

        var catalog = NotificationSenderFilter.BuildCatalog(
            registryEntries,
            openApps: [],
            detectedLocalAiKeys: [],
            iconLoader: null,
            startMenuShortcuts: shortcuts);

        // Unrelated Start Menu shortcut must NOT flood the picker.
        Assert.DoesNotContain(catalog, c => c.CanonicalKey == "randomuninstaller");

        // Edge never persists a web-push URL AUMID and gets its launchable Start Menu .lnk.
        var edge = Assert.Single(catalog, c => c.CanonicalKey == "edge");
        Assert.Equal("MSEdge", edge.AppUserModelId);
        Assert.Equal(@"C:\StartMenu\Microsoft Edge.lnk", edge.ExecutablePath);

        // Thunderbird, Spotify, Antigravity each get enriched with their launchable .lnk & IconPath.
        var tb = Assert.Single(catalog, c => c.CanonicalKey == "thunderbird");
        Assert.Equal(@"C:\StartMenu\Mozilla Thunderbird.lnk", tb.ExecutablePath);
        Assert.Equal(@"C:\Icons\tb.png", tb.IconPath);

        var spotify = Assert.Single(catalog, c => c.CanonicalKey == "spotify");
        Assert.Equal(@"C:\StartMenu\Spotify.lnk", spotify.ExecutablePath);

        var ag = Assert.Single(catalog, c => c.CanonicalKey == "antigravity");
        Assert.Equal(@"C:\StartMenu\Antigravity.lnk", ag.ExecutablePath);
    }

    [Fact]
    public void FileAiHookController_returns_false_with_error_on_missing_exe_or_malformed_json()
    {
        var claudePath = Path.Combine(_tempDir, ".claude", "settings.json");
        var agPath = Path.Combine(_tempDir, ".gemini", "config", "hooks.json");

        var missingExeController = new FileAiHookController(claudePath, agPath, () => null);
        Assert.False(missingExeController.Connect("claude", out var missingErr));
        Assert.False(string.IsNullOrWhiteSpace(missingErr));

        var hookExe = Path.Combine(_tempDir, "Isla.Hook.exe");
        File.WriteAllText(hookExe, "");
        Directory.CreateDirectory(Path.GetDirectoryName(agPath)!);
        File.WriteAllText(agPath, "{ broken json");

        var badJsonController = new FileAiHookController(claudePath, agPath, () => hookExe);
        Assert.False(badJsonController.IsConnected("antigravity"));
        Assert.False(badJsonController.Connect("antigravity", out var badErr));
        Assert.False(string.IsNullOrWhiteSpace(badErr));
        Assert.False(badJsonController.Disconnect("antigravity", out var badDisconnectErr));
        Assert.False(string.IsNullOrWhiteSpace(badDisconnectErr));
    }

    [Fact]
    public void BuildCatalog_resolves_store_app_icon_via_aumid_when_exe_and_icon_uri_are_missing()
    {
        var codexIcon = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 255, 255, 255, 255 }, 4);
        codexIcon.Freeze();

        var registryEntries = new NotificationRegistryEntry[]
        {
            new("OpenAI.Codex_2p2nqsd0c76g0!App", "Codex", null),
        };

        var catalog = NotificationSenderFilter.BuildCatalog(
            registryEntries,
            openApps: [],
            detectedLocalAiKeys: [],
            iconLoader: null,
            startMenuShortcuts: null,
            aumidIconLoader: aumid => aumid == "OpenAI.Codex_2p2nqsd0c76g0!App" ? codexIcon : null);

        var codex = Assert.Single(catalog, c => c.CanonicalKey == "codex");
        Assert.Same(codexIcon, codex.Icon);
        Assert.True(codex.HasIcon);
    }

    [Fact]
    public void EnsurePermissionTimeout_updates_an_old_5s_entry_and_leaves_a_correct_one_untouched()
    {
        var claudePath = Path.Combine(_tempDir, ".claude", "settings.json");
        var agPath = Path.Combine(_tempDir, ".gemini", "config", "hooks.json");
        Directory.CreateDirectory(Path.GetDirectoryName(claudePath)!);

        const string oldJson = """
            {
              "model": "opus",
              "hooks": {
                "Stop": [
                  {
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/Isla/Isla.Hook.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ],
                "PermissionRequest": [
                  {
                    "matcher": "*",
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/tools/orca-agent-hook.exe",
                        "timeout": 5
                      }
                    ]
                  },
                  {
                    "matcher": "*",
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/Isla/Isla.Hook.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ]
              }
            }
            """;
        File.WriteAllText(claudePath, oldJson, new UTF8Encoding(false));

        var controller = new FileAiHookController(claudePath, agPath, () => null);

        Assert.True(controller.EnsurePermissionTimeout(out var err));
        Assert.Null(err);
        Assert.True(File.Exists(claudePath + ".bak"));
        Assert.Equal(oldJson, File.ReadAllText(claudePath + ".bak", Encoding.UTF8));

        var updatedRoot = JsonNode.Parse(File.ReadAllText(claudePath, Encoding.UTF8))!.AsObject();
        Assert.Equal("opus", updatedRoot["model"]!.GetValue<string>());
        var permArray = updatedRoot["hooks"]!["PermissionRequest"]!.AsArray();
        Assert.Equal(5, permArray[0]!["hooks"]![0]!["timeout"]!.GetValue<int>());
        Assert.Equal(330, permArray[1]!["hooks"]![0]!["timeout"]!.GetValue<int>());
        Assert.Equal(5, updatedRoot["hooks"]!["Stop"]![0]!["hooks"]![0]!["timeout"]!.GetValue<int>());

        // Already 330s: must not rewrite the file, create .bak, or bump mtime.
        File.Delete(claudePath + ".bak");
        var before = File.ReadAllText(claudePath, Encoding.UTF8);
        var fixedWriteTime = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(claudePath, fixedWriteTime);

        Assert.True(controller.EnsurePermissionTimeout(out var secondErr));
        Assert.Null(secondErr);
        Assert.False(File.Exists(claudePath + ".bak"));
        Assert.Equal(before, File.ReadAllText(claudePath, Encoding.UTF8));
        Assert.Equal(fixedWriteTime, File.GetLastWriteTimeUtc(claudePath));
    }

    [Fact]
    public void EnsurePermissionTimeout_leaves_missing_or_unhooked_settings_untouched()
    {
        var claudePath = Path.Combine(_tempDir, ".claude", "settings.json");
        var agPath = Path.Combine(_tempDir, ".gemini", "config", "hooks.json");
        var controller = new FileAiHookController(claudePath, agPath, () => null);

        Assert.True(controller.EnsurePermissionTimeout(out var missingErr));
        Assert.Null(missingErr);
        Assert.False(File.Exists(claudePath));

        Directory.CreateDirectory(Path.GetDirectoryName(claudePath)!);
        const string unrelatedJson = """
            {
              // user comment
              "model": "opus",
              "hooks": {
                "PermissionRequest": [
                  {
                    "matcher": "*",
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/tools/other.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ]
              }
            }
            """;
        File.WriteAllText(claudePath, unrelatedJson, new UTF8Encoding(false));
        var fixedWriteTime = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(claudePath, fixedWriteTime);

        Assert.True(controller.EnsurePermissionTimeout(out var unrelatedErr));
        Assert.Null(unrelatedErr);
        Assert.False(File.Exists(claudePath + ".bak"));
        Assert.Equal(unrelatedJson, File.ReadAllText(claudePath, Encoding.UTF8));
        Assert.Equal(fixedWriteTime, File.GetLastWriteTimeUtc(claudePath));
    }
}
