using Isla.Hook;
using Isla.Settings;
using Isla.Widgets.AiLimits;

namespace Isla.Tests;

/// <summary>
/// A different Isla (e.g. a development build) can claim the statusLine with its own
/// Isla.Hook.exe. The running Isla re-points it to its own hook on startup.
/// </summary>
public sealed class StatusLineRepairTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "IslaStatusLineRepair", Guid.NewGuid().ToString("N"));
    private readonly string claudeSettings;
    private readonly string ownHook;
    private readonly string devHook;
    private readonly FileAiStatusLineController controller;

    public StatusLineRepairTests()
    {
        var bin = Path.Combine(dir, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "claude.cmd"), "@echo off");

        claudeSettings = Path.Combine(dir, ".claude", "settings.json");
        ownHook = Path.Combine(dir, "installed", "Isla.Hook.exe");
        devHook = Path.Combine(dir, "dev", "bin", "Release", "Isla.Hook.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(ownHook)!);
        File.WriteAllText(ownHook, "stub");

        controller = new FileAiStatusLineController(
            claudeSettings,
            Path.Combine(dir, ".gemini", "antigravity-cli", "settings.json"),
            () => ownHook,
            searchDirectories: [bin]);
    }

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private void WriteStatusLinePointingAt(string hookExe)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(claudeSettings)!);
        File.WriteAllText(claudeSettings, StatusLineMerger.MergeClaude("{\"model\":\"opus\"}", hookExe));
    }

    [Fact]
    public void UsesHookExe_ignores_slash_direction_and_case()
    {
        var json = StatusLineMerger.MergeClaude("{}", @"C:\Users\Me\AppData\Local\Isla\current\Isla.Hook.exe");

        Assert.True(StatusLineMerger.UsesHookExe(json, "c:/users/me/appdata/local/isla/current/isla.hook.exe"));
        Assert.False(StatusLineMerger.UsesHookExe(json, @"D:\dev\Isla\bin\Release\Isla.Hook.exe"));
        Assert.False(StatusLineMerger.UsesHookExe("{}", @"C:\any\Isla.Hook.exe"));
    }

    [Fact]
    public void Startup_repoints_a_statusLine_that_runs_another_Isla_hook()
    {
        WriteStatusLinePointingAt(devHook);

        controller.EnsureDefaultConnections(new AiLimitsSettings());

        var json = File.ReadAllText(claudeSettings);
        Assert.True(StatusLineMerger.UsesHookExe(json, ownHook));
        Assert.Contains("\"model\"", json); // the user's own settings are kept
    }

    [Fact]
    public void Startup_leaves_a_correct_statusLine_untouched()
    {
        WriteStatusLinePointingAt(ownHook);
        var before = File.ReadAllText(claudeSettings);

        controller.EnsureDefaultConnections(new AiLimitsSettings());

        Assert.Equal(before, File.ReadAllText(claudeSettings));
        Assert.False(File.Exists(claudeSettings + ".bak")); // not even rewritten
    }

    [Fact]
    public void Startup_respects_the_user_turning_the_statusLine_off()
    {
        WriteStatusLinePointingAt(devHook);

        controller.EnsureDefaultConnections(new AiLimitsSettings { ClaudeStatusLineUserDisabled = true });

        Assert.True(StatusLineMerger.UsesHookExe(File.ReadAllText(claudeSettings), devHook));
    }
}
