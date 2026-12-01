using Isla.Widgets.AiLimits;

namespace Isla.Tests;

public class HiddenCliEnvironmentTests
{
    [Fact]
    public void Turns_off_agy_and_claude_auto_updaters_and_keeps_the_rest()
    {
        var env = new Dictionary<string, string?> { ["PATH"] = @"C:\Windows" };

        HiddenCliEnvironment.Apply(env);

        // agy only accepts exactly lowercase "true" ("1" and "TRUE" still spawn its updater,
        // whose new console makes Windows Terminal flash on screen).
        Assert.Equal("true", env["AGY_CLI_DISABLE_AUTO_UPDATE"]);
        Assert.Equal("1", env["DISABLE_AUTOUPDATER"]);
        Assert.Equal(@"C:\Windows", env["PATH"]);
    }
}
