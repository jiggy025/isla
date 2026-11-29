using System.Text;
using System.Text.Json;
using Isla.Hook;

namespace Isla.Widgets.AiLimits;

/// <summary>
/// Connects and disconnects Isla's official <c>statusLine</c> command in
/// Claude Code (<c>~/.claude/settings.json</c>) and Antigravity CLI
/// (<c>~/.gemini/antigravity-cli/settings.json</c>), always creating a <c>.bak</c> backup first.
/// </summary>
public interface IAiStatusLineController
{
    bool IsConnected(string providerId);
    bool Connect(string providerId, out string? error);
    bool Disconnect(string providerId, out string? error);
}

public sealed class FileAiStatusLineController : IAiStatusLineController
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string claudeSettingsPath;
    private readonly string antigravitySettingsPath;
    private readonly Func<string?> resolveHookExePath;

    public FileAiStatusLineController(
        string? claudeSettingsPath = null,
        string? antigravitySettingsPath = null,
        Func<string?>? resolveHookExePath = null)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        this.claudeSettingsPath = claudeSettingsPath
            ?? Path.Combine(userProfile, ".claude", "settings.json");
        this.antigravitySettingsPath = antigravitySettingsPath
            ?? Path.Combine(userProfile, ".gemini", "antigravity-cli", "settings.json");
        this.resolveHookExePath = resolveHookExePath ?? ResolveDefaultHookExePath;
    }

    public bool IsConnected(string providerId)
    {
        var path = TargetPathFor(providerId);
        if (path is null || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return IsAntigravity(providerId)
                ? StatusLineMerger.IsAntigravityInstalled(json)
                : StatusLineMerger.IsClaudeInstalled(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool Connect(string providerId, out string? error)
    {
        error = null;
        var path = TargetPathFor(providerId);
        if (path is null)
        {
            error = $"statusLine is not supported for '{providerId}'.";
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
            var mergedJson = IsAntigravity(providerId)
                ? StatusLineMerger.MergeAntigravity(existingJson, hookExePath)
                : StatusLineMerger.MergeClaude(existingJson, hookExePath);

            var parentDir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            if (exists)
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }

            File.WriteAllText(path, mergedJson, Utf8NoBom);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool Disconnect(string providerId, out string? error)
    {
        error = null;
        var path = TargetPathFor(providerId);
        if (path is null)
        {
            error = $"statusLine is not supported for '{providerId}'.";
            return false;
        }

        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            var existingJson = File.ReadAllText(path, Encoding.UTF8);
            var cleanedJson = IsAntigravity(providerId)
                ? StatusLineMerger.RemoveAntigravity(existingJson)
                : StatusLineMerger.RemoveClaude(existingJson);

            File.Copy(path, path + ".bak", overwrite: true);
            File.WriteAllText(path, cleanedJson, Utf8NoBom);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    private string? TargetPathFor(string providerId)
    {
        if (string.Equals(providerId, HookFraming.DefaultAgent, StringComparison.OrdinalIgnoreCase))
        {
            return claudeSettingsPath;
        }

        if (string.Equals(providerId, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase))
        {
            return antigravitySettingsPath;
        }

        return null;
    }

    private static bool IsAntigravity(string providerId) =>
        string.Equals(providerId, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase);

    internal static string? ResolveDefaultHookExePath()
    {
        var adjacent = Path.Combine(AppContext.BaseDirectory, "Isla.Hook.exe");
        return File.Exists(adjacent) ? adjacent : null;
    }
}
