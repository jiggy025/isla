using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Isla.Hook;

namespace Isla.Tests;

public sealed class ClaudeHooksMergerTests : IDisposable
{
    private readonly string _tempDir;

    public ClaudeHooksMergerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-hooks-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp directory.
        }
    }

    [Fact]
    public void Merge_preserves_existing_hooks_and_is_idempotent()
    {
        const string initialJson = """
            {
              "model": "opus",
              "statusLine": {
                "type": "command",
                "command": "node C:/Users/dev/.claude/statusline.js"
              },
              "enabledPlugins": {
                "superpowers@claude-plugins-official": true
              },
              "hooks": {
                "SessionStart": [
                  {
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/tools/orca-agent-hook.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ],
                "PreToolUse": [
                  {
                    "matcher": "*",
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/tools/orca-agent-hook.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ]
              }
            }
            """;

        const string hookExe = @"D:\Isla\bin\Isla.Hook.exe";

        string mergedOnce = ClaudeHooksMerger.Merge(initialJson, hookExe);
        string mergedTwice = ClaudeHooksMerger.Merge(mergedOnce, hookExe);

        var root = JsonNode.Parse(mergedTwice)!.AsObject();

        // Top-level keys remain untouched.
        Assert.Equal("opus", root["model"]!.GetValue<string>());
        Assert.Equal("node C:/Users/dev/.claude/statusline.js", root["statusLine"]!["command"]!.GetValue<string>());
        Assert.True(root["enabledPlugins"]!["superpowers@claude-plugins-official"]!.GetValue<bool>());

        var hooks = root["hooks"]!.AsObject();

        // Existing orca-agent-hook.exe entries remain untouched.
        Assert.Single(FindHooksByCommand(hooks["SessionStart"]!.AsArray(), "orca-agent-hook.exe"));
        Assert.Single(FindHooksByCommand(hooks["PreToolUse"]!.AsArray(), "orca-agent-hook.exe"));

        // Every unmatched event has exactly 1 Isla entry and no "matcher" on Isla's wrapper.
        foreach (string eventName in ClaudeHooksMerger.UnmatchedEvents)
        {
            var eventArray = hooks[eventName]!.AsArray();
            var islaMatches = FindHooksWithWrapper(eventArray, "Isla.Hook.exe");
            Assert.Single(islaMatches);

            var (wrapper, hook) = islaMatches[0];
            Assert.False(wrapper.ContainsKey("matcher"));
            Assert.Equal("command", hook["type"]!.GetValue<string>());
            Assert.Equal("D:/Isla/bin/Isla.Hook.exe", hook["command"]!.GetValue<string>());
            Assert.Equal(5, hook["timeout"]!.GetValue<int>());
        }

        // Every matched event (including newly created Notification) has exactly 1 Isla entry with "matcher": "*".
        foreach (string eventName in ClaudeHooksMerger.MatchedEvents)
        {
            var eventArray = hooks[eventName]!.AsArray();
            var islaMatches = FindHooksWithWrapper(eventArray, "Isla.Hook.exe");
            Assert.Single(islaMatches);

            var (wrapper, hook) = islaMatches[0];
            Assert.Equal("*", wrapper["matcher"]!.GetValue<string>());
            Assert.Equal("command", hook["type"]!.GetValue<string>());
            Assert.Equal("D:/Isla/bin/Isla.Hook.exe", hook["command"]!.GetValue<string>());
            int expectedTimeout = eventName == "PermissionRequest" ? 330 : 5;
            Assert.Equal(expectedTimeout, hook["timeout"]!.GetValue<int>());
        }
    }

    [Fact]
    public void Merge_updates_path_if_exe_moved()
    {
        string first = ClaudeHooksMerger.Merge("{}", @"C:\OldDir\Isla.Hook.exe");
        string second = ClaudeHooksMerger.Merge(first, @"D:\NewDir\Sub\Isla.Hook.exe");

        var hooks = JsonNode.Parse(second)!["hooks"]!.AsObject();

        foreach (string eventName in ClaudeHooksMerger.UnmatchedEvents.Concat(ClaudeHooksMerger.MatchedEvents))
        {
            var eventArray = hooks[eventName]!.AsArray();
            var islaMatches = FindHooksByCommand(eventArray, "Isla.Hook.exe");
            Assert.Single(islaMatches);
            Assert.Equal("D:/NewDir/Sub/Isla.Hook.exe", islaMatches[0]["command"]!.GetValue<string>());
        }
    }

    [Fact]
    public void Merge_handles_empty_object()
    {
        string merged = ClaudeHooksMerger.Merge("{}", @"C:\App\Isla.Hook.exe");

        var root = JsonNode.Parse(merged)!.AsObject();
        var hooks = root["hooks"]!.AsObject();

        var expectedEvents = ClaudeHooksMerger.UnmatchedEvents.Concat(ClaudeHooksMerger.MatchedEvents).ToList();
        Assert.Equal(12, expectedEvents.Count);
        Assert.Equal(12, hooks.Count);

        foreach (string eventName in expectedEvents)
        {
            Assert.True(hooks.ContainsKey(eventName));
            Assert.Single(FindHooksByCommand(hooks[eventName]!.AsArray(), "Isla.Hook.exe"));
        }
    }

    [Fact]
    public void Merge_gives_PermissionRequest_a_330s_timeout_and_others_5s()
    {
        string merged = ClaudeHooksMerger.Merge("{}", @"C:\App\Isla.Hook.exe");
        var hooks = JsonNode.Parse(merged)!["hooks"]!.AsObject();

        var permHook = Assert.Single(FindHooksByCommand(hooks["PermissionRequest"]!.AsArray(), "Isla.Hook.exe"));
        Assert.Equal(330, permHook["timeout"]!.GetValue<int>());

        foreach (string eventName in ClaudeHooksMerger.UnmatchedEvents.Concat(ClaudeHooksMerger.MatchedEvents))
        {
            if (eventName == "PermissionRequest")
            {
                continue;
            }

            var otherHook = Assert.Single(FindHooksByCommand(hooks[eventName]!.AsArray(), "Isla.Hook.exe"));
            Assert.Equal(5, otherHook["timeout"]!.GetValue<int>());
        }

        // Re-merging an old 5s PermissionRequest entry upgrades its timeout to 330s in-place.
        permHook["timeout"] = 5;
        string upgraded = ClaudeHooksMerger.Merge(JsonNode.Parse(merged)!.ToJsonString(), @"C:\App\Isla.Hook.exe");
        var upgradedHooks = JsonNode.Parse(upgraded)!["hooks"]!.AsObject();
        var upgradedPerm = Assert.Single(FindHooksByCommand(upgradedHooks["PermissionRequest"]!.AsArray(), "Isla.Hook.exe"));
        Assert.Equal(330, upgradedPerm["timeout"]!.GetValue<int>());
    }

    [Fact]
    public void Remove_strips_only_isla_hooks()
    {
        const string initialJson = """
            {
              "statusLine": {
                "type": "command",
                "command": "node statusline.js"
              },
              "hooks": {
                "SessionStart": [
                  {
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/tools/orca-agent-hook.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ],
                "PreToolUse": [
                  {
                    "matcher": "*",
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/tools/orca-agent-hook.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ]
              }
            }
            """;

        string merged = ClaudeHooksMerger.Merge(initialJson, @"C:\Isla\Isla.Hook.exe");
        string cleaned = ClaudeHooksMerger.Remove(merged);

        var root = JsonNode.Parse(cleaned)!.AsObject();
        Assert.Equal("node statusline.js", root["statusLine"]!["command"]!.GetValue<string>());

        var hooks = root["hooks"]!.AsObject();

        // Non-Isla hooks remain intact.
        Assert.Single(FindHooksByCommand(hooks["SessionStart"]!.AsArray(), "orca-agent-hook.exe"));
        Assert.Single(FindHooksByCommand(hooks["PreToolUse"]!.AsArray(), "orca-agent-hook.exe"));

        // Isla hooks are gone everywhere, and events created solely for Isla were cleaned up.
        Assert.Equal(2, hooks.Count);
        foreach (var (_, eventNode) in hooks)
        {
            Assert.Empty(FindHooksByCommand(eventNode!.AsArray(), "Isla.Hook.exe"));
        }
    }

    [Fact]
    public void Cli_preview_install_and_remove_work_on_temp_settings_file()
    {
        string settingsPath = Path.Combine(_tempDir, "nested", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);

        const string originalContent = """
            {
              "model": "sonnet",
              "hooks": {
                "Stop": [
                  {
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/tools/orca-agent-hook.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ]
              }
            }
            """;
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(settingsPath, originalContent, utf8NoBom);

        string hookExePath = Path.Combine(_tempDir, "bin", "Isla.Hook.exe");
        string expectedNormalizedExe = hookExePath.Replace('\\', '/');

        // 1. --preview-hooks prints merged JSON to stdout without modifying the file or creating .bak.
        using var previewOut = new StringWriter();
        using var previewErr = new StringWriter();
        int previewExit = Program.RunCli(
            ["--preview-hooks", "--settings", settingsPath, "--hook-exe", hookExePath],
            previewOut,
            previewErr);

        Assert.Equal(0, previewExit);
        Assert.Equal("", previewErr.ToString());
        Assert.Equal(originalContent, File.ReadAllText(settingsPath, Encoding.UTF8));
        Assert.False(File.Exists(settingsPath + ".bak"));

        var previewRoot = JsonNode.Parse(previewOut.ToString())!.AsObject();
        Assert.Equal("sonnet", previewRoot["model"]!.GetValue<string>());
        Assert.Single(FindHooksByCommand(previewRoot["hooks"]!["Notification"]!.AsArray(), "Isla.Hook.exe"));

        // 2. --install-hooks backs up to .bak and writes merged JSON (UTF-8 without BOM).
        using var installOut = new StringWriter();
        using var installErr = new StringWriter();
        int installExit = Program.RunCli(
            ["--install-hooks", "--settings", settingsPath, "--hook-exe", hookExePath],
            installOut,
            installErr);

        Assert.Equal(0, installExit);
        Assert.Equal("", installErr.ToString());
        Assert.True(File.Exists(settingsPath + ".bak"));
        Assert.Equal(originalContent, File.ReadAllText(settingsPath + ".bak", Encoding.UTF8));

        byte[] installedBytes = File.ReadAllBytes(settingsPath);
        Assert.False(installedBytes.Length >= 3 && installedBytes[0] == 0xEF && installedBytes[1] == 0xBB && installedBytes[2] == 0xBF);

        var installedRoot = JsonNode.Parse(Encoding.UTF8.GetString(installedBytes))!.AsObject();
        var stopIslaHooks = FindHooksByCommand(installedRoot["hooks"]!["Stop"]!.AsArray(), "Isla.Hook.exe");
        Assert.Single(stopIslaHooks);
        Assert.Equal(expectedNormalizedExe, stopIslaHooks[0]["command"]!.GetValue<string>());
        Assert.Single(FindHooksByCommand(installedRoot["hooks"]!["Stop"]!.AsArray(), "orca-agent-hook.exe"));

        // 3. --remove-hooks backs up installed JSON to .bak and removes only Isla hooks.
        using var removeOut = new StringWriter();
        using var removeErr = new StringWriter();
        int removeExit = Program.RunCli(
            ["--remove-hooks", "--settings", settingsPath],
            removeOut,
            removeErr);

        Assert.Equal(0, removeExit);
        Assert.Equal("", removeErr.ToString());
        Assert.True(File.Exists(settingsPath + ".bak"));
        var bakAfterRemove = JsonNode.Parse(File.ReadAllText(settingsPath + ".bak", Encoding.UTF8))!.AsObject();
        Assert.Single(FindHooksByCommand(bakAfterRemove["hooks"]!["Notification"]!.AsArray(), "Isla.Hook.exe"));

        byte[] removedBytes = File.ReadAllBytes(settingsPath);
        Assert.False(removedBytes.Length >= 3 && removedBytes[0] == 0xEF && removedBytes[1] == 0xBB && removedBytes[2] == 0xBF);

        var removedRoot = JsonNode.Parse(Encoding.UTF8.GetString(removedBytes))!.AsObject();
        Assert.Equal("sonnet", removedRoot["model"]!.GetValue<string>());
        Assert.Single(FindHooksByCommand(removedRoot["hooks"]!["Stop"]!.AsArray(), "orca-agent-hook.exe"));
        Assert.Empty(FindHooksByCommand(removedRoot["hooks"]!["Stop"]!.AsArray(), "Isla.Hook.exe"));
        Assert.False(removedRoot["hooks"]!.AsObject().ContainsKey("Notification"));
    }

    [Fact]
    public void Cli_install_creates_missing_parent_dir_and_remove_noop_when_missing()
    {
        string missingSettings = Path.Combine(_tempDir, "new-dir", ".claude", "settings.json");
        string hookExePath = Path.Combine(_tempDir, "Isla.Hook.exe");

        using var removeOut = new StringWriter();
        using var removeErr = new StringWriter();
        int removeExit = Program.RunCli(["--remove-hooks", "--settings", missingSettings], removeOut, removeErr);
        Assert.Equal(0, removeExit);
        Assert.False(File.Exists(missingSettings));

        using var installOut = new StringWriter();
        using var installErr = new StringWriter();
        int installExit = Program.RunCli(
            ["--install-hooks", $"--settings={missingSettings}", $"--hook-exe={hookExePath}"],
            installOut,
            installErr);

        Assert.Equal(0, installExit);
        Assert.Equal("", installErr.ToString());
        Assert.True(File.Exists(missingSettings));
        Assert.False(File.Exists(missingSettings + ".bak"));

        var root = JsonNode.Parse(File.ReadAllText(missingSettings, Encoding.UTF8))!.AsObject();
        Assert.Equal(12, root["hooks"]!.AsObject().Count);
    }

    [Fact]
    public void Remove_and_Merge_do_not_match_unrelated_hook_names_ending_in_isla_hook_exe()
    {
        const string initialJson = """
            {
              "hooks": {
                "SessionStart": [
                  {
                    "hooks": [
                      {
                        "type": "command",
                        "command": "C:/tools/not-Isla.Hook.exe",
                        "timeout": 5
                      }
                    ]
                  }
                ]
              }
            }
            """;

        string merged = ClaudeHooksMerger.Merge(initialJson, @"C:\app\Isla.Hook.exe");
        var mergedSessionStart = JsonNode.Parse(merged)!["hooks"]!["SessionStart"]!.AsArray();
        Assert.Equal(2, mergedSessionStart.Count);

        string cleaned = ClaudeHooksMerger.Remove(merged);
        var cleanedSessionStart = JsonNode.Parse(cleaned)!["hooks"]!["SessionStart"]!.AsArray();
        Assert.Single(cleanedSessionStart);
        Assert.Single(FindHooksByCommand(cleanedSessionStart, "not-Isla.Hook.exe"));
        Assert.Empty(FindHooksByCommand(cleanedSessionStart, "/Isla.Hook.exe"));
    }

    [Fact]
    public void Merge_strips_surrounding_quotes_and_quotes_paths_with_spaces()
    {
        const string pathWithSpaces = @"C:\Program Files\Isla Tools\Isla.Hook.exe";
        const string quotedWithSpaces = @"  ""C:\Program Files\Isla Tools\Isla.Hook.exe""  ";
        const string quotedWithoutSpaces = @"""D:\Isla\Isla.Hook.exe""";

        string merged = ClaudeHooksMerger.Merge("{}", pathWithSpaces);
        string mergedAgain = ClaudeHooksMerger.Merge(merged, quotedWithSpaces);

        var hooks = JsonNode.Parse(mergedAgain)!["hooks"]!.AsObject();
        foreach (string eventName in ClaudeHooksMerger.UnmatchedEvents.Concat(ClaudeHooksMerger.MatchedEvents))
        {
            var matches = FindHooksByCommand(hooks[eventName]!.AsArray(), "Isla.Hook.exe");
            Assert.Single(matches);
            Assert.Equal("\"C:/Program Files/Isla Tools/Isla.Hook.exe\"", matches[0]["command"]!.GetValue<string>());
        }

        string removed = ClaudeHooksMerger.Remove(mergedAgain);
        Assert.Empty(JsonNode.Parse(removed)!["hooks"]!.AsObject());
        Assert.True(ClaudeHooksMerger.IsInstalled(mergedAgain));
        Assert.False(ClaudeHooksMerger.IsInstalled(removed));
        Assert.False(ClaudeHooksMerger.IsInstalled("{not-json"));

        string unquotedResult = ClaudeHooksMerger.Merge("{}", quotedWithoutSpaces);
        var unquotedStop = FindHooksByCommand(
            JsonNode.Parse(unquotedResult)!["hooks"]!["Stop"]!.AsArray(),
            "Isla.Hook.exe");
        Assert.Equal("D:/Isla/Isla.Hook.exe", Assert.Single(unquotedStop)["command"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("--setings")]
    [InlineData("extra-positional")]
    [InlineData("-h")]
    public void Cli_rejects_unknown_flags_and_positional_args_without_modifying_settings(string badArg)
    {
        string settingsPath = Path.Combine(_tempDir, "settings.json");
        const string original = """{"model":"opus"}""";
        File.WriteAllText(settingsPath, original, new UTF8Encoding(false));
        string hookExePath = Path.Combine(_tempDir, "Isla.Hook.exe");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = Program.RunCli(
            ["--install-hooks", badArg, "--settings", settingsPath, "--hook-exe", hookExePath],
            stdout,
            stderr);

        Assert.Equal(1, exit);
        Assert.Contains(badArg, stderr.ToString());
        Assert.Equal(original, File.ReadAllText(settingsPath, Encoding.UTF8));
        Assert.False(File.Exists(settingsPath + ".bak"));
    }

    [Fact]
    public void Cli_rejects_missing_flag_values_without_modifying_settings()
    {
        string settingsPath = Path.Combine(_tempDir, "missing-val-settings.json");
        const string original = """{"model":"sonnet"}""";
        File.WriteAllText(settingsPath, original, new UTF8Encoding(false));
        string hookExePath = Path.Combine(_tempDir, "Isla.Hook.exe");

        string[][] invalidInvocations =
        [
            ["--install-hooks", "--settings"],
            ["--install-hooks", "--settings="],
            ["--install-hooks", "--settings", "--hook-exe", hookExePath],
            ["--install-hooks", "--settings", settingsPath, "--hook-exe"],
            ["--install-hooks", "--settings", settingsPath, "--hook-exe="],
            ["--settings", settingsPath]
        ];

        foreach (string[] args in invalidInvocations)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exit = Program.RunCli(args, stdout, stderr);

            Assert.Equal(1, exit);
            Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));
            Assert.Equal(original, File.ReadAllText(settingsPath, Encoding.UTF8));
        }
    }

    [Fact]
    public void Cli_resolves_hook_exe_from_base_directory_when_hosted_by_dotnet_and_fails_when_missing()
    {
        string settingsPath = Path.Combine(_tempDir, "host-settings.json");
        File.WriteAllText(settingsPath, "{}", new UTF8Encoding(false));

        string hostDirWithExe = Path.Combine(_tempDir, "with-exe");
        Directory.CreateDirectory(hostDirWithExe);
        string localExe = Path.Combine(hostDirWithExe, "Isla.Hook.exe");
        File.WriteAllText(localExe, "");

        using var okOut = new StringWriter();
        using var okErr = new StringWriter();
        int okExit = Program.RunCliWithHost(
            ["--preview-hooks", "--settings", settingsPath],
            okOut,
            okErr,
            @"C:\Program Files\dotnet\dotnet.exe",
            hostDirWithExe,
            File.Exists);

        Assert.Equal(0, okExit);
        Assert.Equal("", okErr.ToString());
        var previewRoot = JsonNode.Parse(okOut.ToString())!.AsObject();
        var stopHooks = FindHooksByCommand(previewRoot["hooks"]!["Stop"]!.AsArray(), "Isla.Hook.exe");
        Assert.Equal(localExe.Replace('\\', '/'), Assert.Single(stopHooks)["command"]!.GetValue<string>());

        string emptyDir = Path.Combine(_tempDir, "without-exe");
        Directory.CreateDirectory(emptyDir);
        using var failOut = new StringWriter();
        using var failErr = new StringWriter();
        int failExit = Program.RunCliWithHost(
            ["--install-hooks", "--settings", settingsPath],
            failOut,
            failErr,
            @"C:\Program Files\dotnet\dotnet.exe",
            emptyDir,
            File.Exists);

        Assert.Equal(1, failExit);
        Assert.Contains("--hook-exe", failErr.ToString());
        Assert.Equal("{}", File.ReadAllText(settingsPath, Encoding.UTF8));
    }

    private static List<JsonObject> FindHooksByCommand(JsonArray eventArray, string commandSubstring)
        => FindHooksWithWrapper(eventArray, commandSubstring).Select(x => x.Hook).ToList();

    private static List<(JsonObject Wrapper, JsonObject Hook)> FindHooksWithWrapper(JsonArray eventArray, string commandSubstring)
    {
        var matches = new List<(JsonObject Wrapper, JsonObject Hook)>();
        foreach (JsonNode? wrapperNode in eventArray)
        {
            if (wrapperNode is not JsonObject wrapper || wrapper["hooks"] is not JsonArray hooksArray)
            {
                continue;
            }

            foreach (JsonNode? hookNode in hooksArray)
            {
                if (hookNode is not JsonObject hook)
                {
                    continue;
                }

                string? command = hook["command"]?.GetValue<string?>();
                if (!string.IsNullOrEmpty(command) &&
                    command.Contains(commandSubstring, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add((wrapper, hook));
                }
            }
        }

        return matches;
    }
}
