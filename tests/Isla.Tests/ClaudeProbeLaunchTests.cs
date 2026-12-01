using Isla.Widgets.AiLimits;

namespace Isla.Tests;

public class ClaudeProbeLaunchTests
{
    [Fact]
    public void Command_line_skips_mcp_servers_and_loads_hooks_off_settings()
    {
        var cmd = ClaudeProbeLaunch.BuildCommandLine(
            @"C:\npm\claude.cmd", @"C:\probe\empty-mcp.json", @"C:\probe\probe-settings.json");

        Assert.Equal(
            "\"C:\\npm\\claude.cmd\" --strict-mcp-config --mcp-config \"C:\\probe\\empty-mcp.json\" --settings \"C:\\probe\\probe-settings.json\"",
            cmd);
    }

    [Fact]
    public void Command_line_leaves_out_options_whose_files_are_missing()
    {
        Assert.Equal("\"C:\\npm\\claude.cmd\"", ClaudeProbeLaunch.BuildCommandLine(@"C:\npm\claude.cmd", null, null));
    }

    [Fact]
    public void Probe_settings_turn_off_all_hooks()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(ClaudeProbeLaunch.ProbeSettingsJson);
        Assert.True(doc.RootElement.GetProperty("disableAllHooks").GetBoolean());
    }

    [Fact]
    public void Environment_disables_auto_updater_and_keeps_the_rest()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = @"C:\Windows",
            ["CI"] = "true",
            ["CLAUDECODE"] = "1",
        };

        ClaudeProbeLaunch.ApplyProbeEnvironment(env);

        Assert.Equal("1", env["DISABLE_AUTOUPDATER"]);
        Assert.Equal("xterm-256color", env["TERM"]);
        Assert.False(env.ContainsKey("CI"));
        Assert.False(env.ContainsKey("CLAUDECODE"));
        Assert.Equal(@"C:\Windows", env["PATH"]);
    }
}
