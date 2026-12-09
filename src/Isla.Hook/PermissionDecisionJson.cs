namespace Isla.Hook;

/// <summary>
/// Claude Code's <c>PermissionRequest</c> hook decision output. Only a one-request
/// allow/deny: never <c>updatedPermissions</c> or <c>updatedInput</c>.
/// </summary>
public static class PermissionDecisionJson
{
    public const string DenyMessage = "Denied from Isla";

    public static string? For(string? decision) => decision switch
    {
        "allow" => """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}""",
        "deny" => """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"Denied from Isla"}}}""",
        _ => null
    };
}
