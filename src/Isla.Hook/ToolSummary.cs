using System.Text;
using System.Text.Json;

namespace Isla.Hook;

/// <summary>
/// One-line description of what a tool call is about to do, shown on Isla's Approve/Deny row.
/// Never truncates; the caller only shortens it to fit the pipe frame.
/// </summary>
public static class ToolSummary
{
    public static string Describe(string? toolName, JsonElement? toolInput)
    {
        string name = toolName ?? "";
        if (toolInput is not { ValueKind: JsonValueKind.Object } input)
        {
            return name;
        }

        string? primaryKey = name switch
        {
            "Bash" or "PowerShell" => "command",
            "Edit" or "Write" or "Read" => "file_path",
            "NotebookEdit" => "notebook_path",
            _ => null
        };

        if (primaryKey is not null
            && input.TryGetProperty(primaryKey, out JsonElement primary)
            && primary.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(primary.GetString()))
        {
            return primary.GetString()!;
        }

        // Compact JSON values keep strings quoted and nested objects on one line.
        var sb = new StringBuilder();
        foreach (JsonProperty prop in input.EnumerateObject())
        {
            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(prop.Name).Append('=').Append(prop.Value.GetRawText());
        }

        return sb.Length == 0 ? name : sb.ToString();
    }
}
