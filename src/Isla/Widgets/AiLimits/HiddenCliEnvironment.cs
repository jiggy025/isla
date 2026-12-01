namespace Isla.Widgets.AiLimits;

/// <summary>
/// Environment for the AI CLIs Isla runs in the background (<c>agy models</c>,
/// <c>claude auth status</c>). They must never start their own auto-updaters there:
/// agy's updater (<c>agy --bg-updater</c>, at most once per check interval) opens a
/// new console, and because Windows Terminal is the default terminal that shows up as a
/// terminal window flashing on screen when you refresh after a while. The user's own
/// agy/claude still update normally; this only applies to Isla's hidden runs.
/// </summary>
public static class HiddenCliEnvironment
{
    public static void Apply(IDictionary<string, string?> env)
    {
        // Must be exactly lowercase "true": agy ignores "1" and "TRUE" (checked against its log).
        env["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        env["DISABLE_AUTOUPDATER"] = "1";
    }
}
