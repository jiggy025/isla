using System.Text.Json.Nodes;
using Isla.Widgets.AiLimits;
using Isla.Widgets.General;

namespace Isla.Tests;

public sealed class UninstallCleanupTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "IslaUninstallTests", Guid.NewGuid().ToString("N"));
    private readonly string claudeSettings;
    private readonly string agyHooks;
    private readonly string agySettings;
    private readonly FileAiHookController hooks;
    private readonly FileAiStatusLineController statusLines;

    public UninstallCleanupTests()
    {
        Directory.CreateDirectory(dir);
        claudeSettings = Path.Combine(dir, "claude", "settings.json");
        agyHooks = Path.Combine(dir, "gemini", "config", "hooks.json");
        agySettings = Path.Combine(dir, "gemini", "antigravity-cli", "settings.json");

        var hookExe = Path.Combine(dir, "Isla.Hook.exe");
        File.WriteAllText(hookExe, "");
        hooks = new FileAiHookController(claudeSettings, agyHooks, () => hookExe);
        statusLines = new FileAiStatusLineController(claudeSettings, agySettings, () => hookExe, searchDirectories: []);
    }

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Removes_islas_hooks_and_status_lines_but_keeps_the_users_settings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(claudeSettings)!);
        File.WriteAllText(claudeSettings, "{ \"model\": \"opus\" }");
        Assert.True(hooks.Connect("claude", out _));
        Assert.True(hooks.Connect("antigravity", out _));
        Assert.True(statusLines.Connect("claude", out _));
        Assert.True(statusLines.Connect("antigravity", out _));

        var errors = UninstallCleanup.Run(hooks, statusLines);

        Assert.Empty(errors);
        Assert.False(hooks.IsConnected("claude"));
        Assert.False(hooks.IsConnected("antigravity"));
        Assert.False(statusLines.IsConnected("claude"));
        Assert.False(statusLines.IsConnected("antigravity"));
        Assert.Equal("opus", JsonNode.Parse(File.ReadAllText(claudeSettings))!["model"]!.GetValue<string>());
    }

    [Fact]
    public void Leaves_files_without_isla_entries_untouched()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(claudeSettings)!);
        const string original = "{ \"model\": \"opus\" }";
        File.WriteAllText(claudeSettings, original);

        var errors = UninstallCleanup.Run(hooks, statusLines);

        Assert.Empty(errors);
        Assert.Equal(original, File.ReadAllText(claudeSettings)); // not even reformatted
        Assert.False(File.Exists(claudeSettings + ".bak"));
        Assert.False(File.Exists(agyHooks));
        Assert.False(File.Exists(agySettings));
    }
}
