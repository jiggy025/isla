using System.Text;
using System.Text.Json.Nodes;
using Isla.Hook;

namespace Isla.Tests;

public sealed class AntigravityHooksMergerTests : IDisposable
{
    private readonly string _tempDir;

    public AntigravityHooksMergerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"isla-ag-hooks-test-{Guid.NewGuid():N}");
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
    public void Merge_creates_flat_and_grouped_isla_hooks_preserves_siblings_and_is_idempotent()
    {
        const string initialJson = """
            {
              "my-other-hook": {
                "Stop": [
                  {
                    "type": "command",
                    "command": "echo done",
                    "timeout": 10
                  }
                ]
              }
            }
            """;

        const string hookExe = @"D:\Isla\bin\Isla.Hook.exe";

        string mergedOnce = AntigravityHooksMerger.Merge(initialJson, hookExe);
        string mergedTwice = AntigravityHooksMerger.Merge(mergedOnce, hookExe);

        var root = JsonNode.Parse(mergedTwice)!.AsObject();

        // Sibling hook group stays untouched.
        Assert.Equal("echo done", root["my-other-hook"]!["Stop"]![0]!["command"]!.GetValue<string>());

        var isla = root[AntigravityHooksMerger.GroupName]!.AsObject();
        const string expectedCommand = "D:/Isla/bin/Isla.Hook.exe --agent antigravity";

        // Flat events: direct handler array [{ type, command, timeout }].
        foreach (string eventName in AntigravityHooksMerger.FlatEvents)
        {
            var arr = isla[eventName]!.AsArray();
            Assert.Single(arr);
            var handler = arr[0]!.AsObject();
            Assert.False(handler.ContainsKey("matcher"));
            Assert.False(handler.ContainsKey("hooks"));
            Assert.Equal("command", handler["type"]!.GetValue<string>());
            Assert.Equal(expectedCommand, handler["command"]!.GetValue<string>());
            Assert.Equal(5, handler["timeout"]!.GetValue<int>());
        }

        // Grouped events: [{ matcher: "*", hooks: [{ type, command, timeout }] }].
        foreach (string eventName in AntigravityHooksMerger.GroupedEvents)
        {
            var arr = isla[eventName]!.AsArray();
            Assert.Single(arr);
            var wrapper = arr[0]!.AsObject();
            Assert.Equal("*", wrapper["matcher"]!.GetValue<string>());
            var inner = wrapper["hooks"]!.AsArray();
            Assert.Single(inner);
            var handler = inner[0]!.AsObject();
            Assert.Equal("command", handler["type"]!.GetValue<string>());
            Assert.Equal(expectedCommand, handler["command"]!.GetValue<string>());
            Assert.Equal(5, handler["timeout"]!.GetValue<int>());
        }

        // Never hook PreToolUse on Antigravity: its contract requires a permission decision
        // and passive notifiers must never block or override tool permissions.
        Assert.False(isla.ContainsKey("PreToolUse"));

        Assert.True(AntigravityHooksMerger.IsInstalled(mergedTwice));
    }

    [Fact]
    public void Merge_quotes_paths_with_spaces_and_updates_in_place_when_moved()
    {
        string first = AntigravityHooksMerger.Merge("{}", @"C:\Old\Isla.Hook.exe");
        string second = AntigravityHooksMerger.Merge(first, @"C:\Program Files\Isla Tools\Isla.Hook.exe");

        var isla = JsonNode.Parse(second)![AntigravityHooksMerger.GroupName]!.AsObject();
        Assert.Equal(
            "\"C:/Program Files/Isla Tools/Isla.Hook.exe\" --agent antigravity",
            isla["Stop"]![0]!["command"]!.GetValue<string>());
        Assert.Equal(
            "\"C:/Program Files/Isla Tools/Isla.Hook.exe\" --agent antigravity",
            isla["PostToolUse"]![0]!["hooks"]![0]!["command"]!.GetValue<string>());
    }

    [Fact]
    public void Remove_deletes_only_isla_group_and_preserves_other_hooks()
    {
        const string initialJson = """
            {
              "custom-lint": {
                "PreToolUse": [
                  {
                    "matcher": "*",
                    "hooks": [
                      { "type": "command", "command": "lint.exe" }
                    ]
                  }
                ]
              }
            }
            """;

        string merged = AntigravityHooksMerger.Merge(initialJson, @"D:\Isla\Isla.Hook.exe");
        Assert.True(AntigravityHooksMerger.IsInstalled(merged));

        string removed = AntigravityHooksMerger.Remove(merged);
        Assert.False(AntigravityHooksMerger.IsInstalled(removed));

        var root = JsonNode.Parse(removed)!.AsObject();
        Assert.False(root.ContainsKey(AntigravityHooksMerger.GroupName));
        Assert.True(root.ContainsKey("custom-lint"));
        Assert.Equal("lint.exe", root["custom-lint"]!["PreToolUse"]![0]!["hooks"]![0]!["command"]!.GetValue<string>());
    }

    [Fact]
    public void IsInstalled_returns_false_for_empty_missing_or_invalid_json()
    {
        Assert.False(AntigravityHooksMerger.IsInstalled(""));
        Assert.False(AntigravityHooksMerger.IsInstalled("{}"));
        Assert.False(AntigravityHooksMerger.IsInstalled("{not-json"));
        Assert.False(AntigravityHooksMerger.IsInstalled("""{"other":{"Stop":[]}}"""));
    }

    [Fact]
    public void Cli_preview_install_and_remove_antigravity_hooks_work_and_reject_unknown_flags()
    {
        string hooksPath = Path.Combine(_tempDir, ".gemini", "config", "hooks.json");
        Directory.CreateDirectory(Path.GetDirectoryName(hooksPath)!);

        const string original = """{"sibling":{"Stop":[{"type":"command","command":"echo ok"}]}}""";
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(hooksPath, original, utf8NoBom);

        string hookExePath = Path.Combine(_tempDir, "Isla.Hook.exe");

        // Preview leaves file untouched and writes no .bak.
        using var previewOut = new StringWriter();
        using var previewErr = new StringWriter();
        int previewExit = Program.RunCli(
            ["--preview-antigravity-hooks", "--settings", hooksPath, "--hook-exe", hookExePath],
            previewOut,
            previewErr);

        Assert.Equal(0, previewExit);
        Assert.Equal("", previewErr.ToString());
        Assert.Equal(original, File.ReadAllText(hooksPath, Encoding.UTF8));
        Assert.False(File.Exists(hooksPath + ".bak"));
        Assert.True(AntigravityHooksMerger.IsInstalled(previewOut.ToString()));

        // Install backs up to .bak and writes UTF-8 without BOM.
        using var installOut = new StringWriter();
        using var installErr = new StringWriter();
        int installExit = Program.RunCli(
            ["--install-antigravity-hooks", "--settings", hooksPath, "--hook-exe", hookExePath],
            installOut,
            installErr);

        Assert.Equal(0, installExit);
        Assert.Equal("", installErr.ToString());
        Assert.True(File.Exists(hooksPath + ".bak"));
        Assert.Equal(original, File.ReadAllText(hooksPath + ".bak", Encoding.UTF8));

        byte[] installedBytes = File.ReadAllBytes(hooksPath);
        Assert.False(installedBytes.Length >= 3 && installedBytes[0] == 0xEF && installedBytes[1] == 0xBB && installedBytes[2] == 0xBF);
        Assert.True(AntigravityHooksMerger.IsInstalled(Encoding.UTF8.GetString(installedBytes)));

        // Unknown flag rejected without touching file.
        using var badOut = new StringWriter();
        using var badErr = new StringWriter();
        int badExit = Program.RunCli(
            ["--install-antigravity-hooks", "--bogus", "--settings", hooksPath, "--hook-exe", hookExePath],
            badOut,
            badErr);
        Assert.Equal(1, badExit);
        Assert.Contains("--bogus", badErr.ToString());

        // Remove strips only "isla" and preserves sibling.
        using var removeOut = new StringWriter();
        using var removeErr = new StringWriter();
        int removeExit = Program.RunCli(
            ["--remove-antigravity-hooks", "--settings", hooksPath],
            removeOut,
            removeErr);

        Assert.Equal(0, removeExit);
        Assert.Equal("", removeErr.ToString());
        var removedContent = File.ReadAllText(hooksPath, Encoding.UTF8);
        Assert.False(AntigravityHooksMerger.IsInstalled(removedContent));
        Assert.True(JsonNode.Parse(removedContent)!.AsObject().ContainsKey("sibling"));
    }
}
