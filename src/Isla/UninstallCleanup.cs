using Isla.Hook;
using Isla.Widgets.AiLimits;
using Isla.Widgets.General;

namespace Isla;

/// <summary>
/// Undoes what Isla added to other apps' settings, so uninstalling leaves no dangling
/// commands pointing at a deleted Isla.Hook.exe: the live hooks and the statusLine in
/// Claude Code and Antigravity. Only Isla's own entries are removed (the mergers check
/// the command), and a file is rewritten only when it actually contains one of them.
/// </summary>
public static class UninstallCleanup
{
    private static readonly string[] Agents = [HookFraming.DefaultAgent, HookFraming.AntigravityAgent];

    /// <summary>Runs every removal, even if one fails. Returns the errors (empty when all went fine).</summary>
    public static IReadOnlyList<string> Run(IAiHookController hooks, IAiStatusLineController statusLines)
    {
        var errors = new List<string>();
        foreach (var agent in Agents)
        {
            // Check first: Disconnect always rewrites the file (and its .bak), even with nothing to remove.
            if (hooks.IsConnected(agent) && !hooks.Disconnect(agent, out var hookError))
            {
                errors.Add($"{agent} hooks: {hookError}");
            }

            if (statusLines.IsConnected(agent) && !statusLines.Disconnect(agent, out var statusError))
            {
                errors.Add($"{agent} statusLine: {statusError}");
            }
        }

        return errors;
    }
}
