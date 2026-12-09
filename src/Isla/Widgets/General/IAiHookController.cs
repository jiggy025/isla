using System.Text;
using System.Text.Json;
using Isla.Hook;

namespace Isla.Widgets.General;

/// <summary>
/// Connects and disconnects Isla's live AI hooks (e.g. Claude Code and Antigravity)
/// directly from General Space's tile context menu, always creating a <c>.bak</c> backup first.
/// </summary>
public interface IAiHookController
{
    bool SupportsHooks(string canonicalKey);
    bool IsConnected(string canonicalKey);
    bool Connect(string canonicalKey, out string? error);
    bool Disconnect(string canonicalKey, out string? error);
    bool EnsurePermissionTimeout(out string? error);
}

public sealed class FileAiHookController : IAiHookController
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string claudeSettingsPath;
    private readonly string antigravityHooksPath;
    private readonly Func<string?> resolveHookExePath;

    public FileAiHookController(
        string? claudeSettingsPath = null,
        string? antigravityHooksPath = null,
        Func<string?>? resolveHookExePath = null)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        this.claudeSettingsPath = claudeSettingsPath
            ?? Path.Combine(userProfile, ".claude", "settings.json");
        this.antigravityHooksPath = antigravityHooksPath
            ?? Path.Combine(userProfile, ".gemini", "config", "hooks.json");
        this.resolveHookExePath = resolveHookExePath ?? ResolveDefaultHookExePath;
    }

    public bool SupportsHooks(string canonicalKey) =>
        string.Equals(canonicalKey, "claude", StringComparison.OrdinalIgnoreCase)
        || string.Equals(canonicalKey, "antigravity", StringComparison.OrdinalIgnoreCase);

    public bool IsConnected(string canonicalKey)
    {
        var path = TargetPathFor(canonicalKey);
        if (path is null || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return IsAntigravity(canonicalKey)
                ? AntigravityHooksMerger.IsInstalled(json)
                : ClaudeHooksMerger.IsInstalled(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool Connect(string canonicalKey, out string? error)
    {
        error = null;
        var path = TargetPathFor(canonicalKey);
        if (path is null)
        {
            error = $"Live hooks are not supported for '{canonicalKey}'.";
            return false;
        }

        var hookExePath = resolveHookExePath();
        if (string.IsNullOrWhiteSpace(hookExePath) || !File.Exists(hookExePath))
        {
            error = "Could not find Isla.Hook.exe beside Isla.exe.";
            return false;
        }

        try
        {
            var exists = File.Exists(path);
            var existingJson = exists ? File.ReadAllText(path, Encoding.UTF8) : "{}";
            var mergedJson = IsAntigravity(canonicalKey)
                ? AntigravityHooksMerger.Merge(existingJson, hookExePath)
                : ClaudeHooksMerger.Merge(existingJson, hookExePath);

            var parentDir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            if (exists)
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }

            AtomicFile.WriteAllText(path, mergedJson, Utf8NoBom);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool Disconnect(string canonicalKey, out string? error)
    {
        error = null;
        var path = TargetPathFor(canonicalKey);
        if (path is null)
        {
            error = $"Live hooks are not supported for '{canonicalKey}'.";
            return false;
        }

        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            var existingJson = File.ReadAllText(path, Encoding.UTF8);
            var cleanedJson = IsAntigravity(canonicalKey)
                ? AntigravityHooksMerger.Remove(existingJson)
                : ClaudeHooksMerger.Remove(existingJson);

            File.Copy(path, path + ".bak", overwrite: true);
            AtomicFile.WriteAllText(path, cleanedJson, Utf8NoBom);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Ensures Isla's <c>PermissionRequest</c> hook entry in <c>~/.claude/settings.json</c>
    /// has the 330 s timeout. Leaves missing, unhooked, or already-330 s files untouched.
    /// </summary>
    public bool EnsurePermissionTimeout(out string? error)
    {
        error = null;
        if (!File.Exists(claudeSettingsPath))
        {
            return true;
        }

        try
        {
            var existingJson = File.ReadAllText(claudeSettingsPath, Encoding.UTF8);
            if (!ClaudeHooksMerger.TryEnsurePermissionTimeout(existingJson, out var updatedJson))
            {
                return true;
            }

            File.Copy(claudeSettingsPath, claudeSettingsPath + ".bak", overwrite: true);
            AtomicFile.WriteAllText(claudeSettingsPath, updatedJson, Utf8NoBom);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    private string? TargetPathFor(string canonicalKey)
    {
        if (string.Equals(canonicalKey, "claude", StringComparison.OrdinalIgnoreCase))
        {
            return claudeSettingsPath;
        }

        if (string.Equals(canonicalKey, "antigravity", StringComparison.OrdinalIgnoreCase))
        {
            return antigravityHooksPath;
        }

        return null;
    }

    private static bool IsAntigravity(string canonicalKey) =>
        string.Equals(canonicalKey, "antigravity", StringComparison.OrdinalIgnoreCase);

    internal static string? ResolveDefaultHookExePath()
    {
        var adjacent = Path.Combine(AppContext.BaseDirectory, "Isla.Hook.exe");
        if (File.Exists(adjacent))
        {
            return adjacent;
        }

        return null;
    }
}
