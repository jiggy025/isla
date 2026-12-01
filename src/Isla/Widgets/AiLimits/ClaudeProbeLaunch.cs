namespace Isla.Widgets.AiLimits;

/// <summary>
/// How the hidden Claude Code session used to read <c>/usage</c> is launched. Kept as pure
/// functions so the command line and environment can be unit-tested without starting Claude.
/// <para>
/// The probe is not a real coding session, so it runs as lightly as possible:
/// no MCP servers (<c>--strict-mcp-config</c> with an empty config), no hooks
/// (<see cref="ProbeSettingsJson"/>: otherwise every refresh would fire your
/// SessionStart hooks, e.g. superpowers or Orca, as if you had opened a new session),
/// and no background auto-update check. <c>--bare</c> can't be used: it skips the OAuth login
/// that <c>/usage</c> needs to show subscription limits.
/// </para>
/// </summary>
public static class ClaudeProbeLaunch
{
    /// <summary>Settings layered on top of the user's for the probe only: turn every hook off.</summary>
    public const string ProbeSettingsJson = "{\"disableAllHooks\":true}";

    /// <param name="emptyMcpConfigPath">An empty MCP config, or null if it couldn't be written.</param>
    /// <param name="probeSettingsPath">A file holding <see cref="ProbeSettingsJson"/>, or null if it couldn't be written.</param>
    public static string BuildCommandLine(string claudeExePath, string? emptyMcpConfigPath, string? probeSettingsPath)
    {
        var cmd = $"\"{claudeExePath}\"";
        if (emptyMcpConfigPath is not null)
        {
            cmd += $" --strict-mcp-config --mcp-config \"{emptyMcpConfigPath}\"";
        }
        if (probeSettingsPath is not null)
        {
            cmd += $" --settings \"{probeSettingsPath}\"";
        }
        return cmd;
    }

    /// <summary>Adjusts a copy of Isla's environment for the probe.</summary>
    public static void ApplyProbeEnvironment(IDictionary<string, string> env)
    {
        // Arrow keys and screen redraws behave in the pseudo-console like a real terminal.
        env["TERM"] = "xterm-256color";
        // Skip Claude's background auto-update check (measured: ~0.4 s faster per probe).
        env["DISABLE_AUTOUPDATER"] = "1";
        // Don't let Claude think it's non-interactive or nested inside another Claude session.
        env.Remove("CI");
        env.Remove("CLAUDECODE");
    }
}
