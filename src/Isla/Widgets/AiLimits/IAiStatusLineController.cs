using System.Text;
using System.Text.Json;
using Isla.Hook;
using Isla.Settings;

namespace Isla.Widgets.AiLimits;

/// <summary>
/// Detects installed AI CLIs (<c>claude</c>, <c>agy</c>) and connects/disconnects Isla's official
/// <c>statusLine</c> command in Claude Code (<c>~/.claude/settings.json</c>) and Antigravity CLI
/// (<c>~/.gemini/antigravity-cli/settings.json</c>), always creating a <c>.bak</c> backup first.
/// </summary>
public interface IAiStatusLineController
{
    string? ResolveCliExecutablePath(string providerId);
    bool IsCliInstalled(string providerId);
    bool IsConnected(string providerId);
    bool Connect(string providerId, out string? error);
    bool Disconnect(string providerId, out string? error);
}

public sealed class FileAiStatusLineController : IAiStatusLineController
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] ClaudeExecutableNames = ["claude.exe", "claude.cmd", "claude.bat", "claude.ps1"];
    private static readonly string[] AntigravityExecutableNames = ["agy.exe", "agy.cmd", "agy.bat", "agy.ps1"];

    private readonly string claudeSettingsPath;
    private readonly string antigravitySettingsPath;
    private readonly Func<string?> resolveHookExePath;
    private readonly IReadOnlyList<string>? explicitSearchDirectories;

    public FileAiStatusLineController(
        string? claudeSettingsPath = null,
        string? antigravitySettingsPath = null,
        Func<string?>? resolveHookExePath = null,
        IReadOnlyList<string>? searchDirectories = null)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        this.claudeSettingsPath = claudeSettingsPath
            ?? Path.Combine(userProfile, ".claude", "settings.json");
        this.antigravitySettingsPath = antigravitySettingsPath
            ?? Path.Combine(userProfile, ".gemini", "antigravity-cli", "settings.json");
        this.resolveHookExePath = resolveHookExePath ?? ResolveDefaultHookExePath;
        this.explicitSearchDirectories = searchDirectories;
    }

    public bool IsCliInstalled(string providerId) => ResolveCliExecutablePath(providerId) is not null;

    public string? ResolveCliExecutablePath(string providerId)
    {
        var names = ExecutableNamesFor(providerId);
        if (names is null)
        {
            return null;
        }

        foreach (var dir in GetSearchDirectories(providerId))
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            foreach (var exeName in names)
            {
                try
                {
                    var candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Automatically connects <c>statusLine</c> on startup for any supported CLI that is
    /// installed on this machine, unless the user explicitly turned that toggle off.
    /// </summary>
    public void EnsureDefaultConnections(AiLimitsSettings? settings)
    {
        var effective = settings ?? new AiLimitsSettings();
        TryAutoConnect(HookFraming.DefaultAgent, effective.ClaudeStatusLineUserDisabled);
        TryAutoConnect(HookFraming.AntigravityAgent, effective.AntigravityStatusLineUserDisabled);
    }

    private void TryAutoConnect(string providerId, bool userDisabled)
    {
        if (userDisabled || !IsCliInstalled(providerId))
        {
            return;
        }

        // Connected to THIS Isla's hook: nothing to do (and don't rewrite the user's file).
        // Connected to another Isla's hook (e.g. a dev build that ran once): re-point it,
        // or the statusLine breaks as soon as that build folder changes or disappears.
        if (IsConnected(providerId) && UsesOwnHook(providerId))
        {
            return;
        }

        Connect(providerId, out _);
    }

    private bool UsesOwnHook(string providerId)
    {
        var ownHook = resolveHookExePath();
        if (string.IsNullOrWhiteSpace(ownHook) || !File.Exists(ownHook))
        {
            return true; // can't tell (or can't repair): leave it as it is
        }

        var path = TargetPathFor(providerId);
        try
        {
            return path is not null && StatusLineMerger.UsesHookExe(File.ReadAllText(path, Encoding.UTF8), ownHook);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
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

            AtomicFile.WriteAllText(path, mergedJson, Utf8NoBom);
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
            AtomicFile.WriteAllText(path, cleanedJson, Utf8NoBom);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    private IEnumerable<string> GetSearchDirectories(string providerId)
    {
        if (explicitSearchDirectories is not null)
        {
            return explicitSearchDirectories;
        }

        var dirs = new List<string>();
        var envPath = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            foreach (var raw in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var expanded = ExpandPathEntry(raw);
                if (expanded.Length > 0)
                {
                    dirs.Add(expanded);
                }
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        dirs.Add(Path.Combine(userProfile, ".local", "bin"));
        dirs.Add(Path.Combine(appData, "npm"));

        if (IsAntigravity(providerId))
        {
            dirs.Add(Path.Combine(localAppData, "agy", "bin"));
            dirs.Add(Path.Combine(localAppData, "Programs", "antigravity-cli"));
            dirs.Add(Path.Combine(localAppData, "Antigravity"));
        }
        else
        {
            dirs.Add(Path.Combine(userProfile, ".claude", "local"));
            dirs.Add(Path.Combine(localAppData, "Programs", "claude-code"));
            dirs.Add(Path.Combine(localAppData, "AnthropicClaude"));
        }

        return dirs;
    }

    public static string ExpandPathEntry(string raw)
    {
        var trimmed = raw.Trim().Trim('"');
        return trimmed.Length == 0 ? "" : Environment.ExpandEnvironmentVariables(trimmed);
    }

    private static string[]? ExecutableNamesFor(string providerId)
    {
        if (string.Equals(providerId, HookFraming.DefaultAgent, StringComparison.OrdinalIgnoreCase))
        {
            return ClaudeExecutableNames;
        }

        if (string.Equals(providerId, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase))
        {
            return AntigravityExecutableNames;
        }

        return null;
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
