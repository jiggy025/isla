using System.Text;

namespace Isla.Hook;

/// <summary>
/// Entry point invoked by Claude Code hooks. Reads hook JSON from stdin,
/// forwards a compact line to Isla's named pipe (for Claude Desktop <c>PermissionRequest</c>,
/// relaying the user's Approve/Deny click on stdout when enabled), and always exits 0 so
/// Claude Code is never blocked on Isla (exit code 2 blocks prompts/tools).
/// Also provides <c>--preview-hooks</c>, <c>--install-hooks</c>, and
/// <c>--remove-hooks</c> for safe, idempotent <c>~/.claude/settings.json</c> setup.
/// </summary>
public static class Program
{
    private enum HookCliAction
    {
        None,
        Preview,
        Install,
        Remove
    }

    private enum HookCliTarget
    {
        Claude,
        Antigravity
    }

    private const string HookExeFileName = "Isla.Hook.exe";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static int Main(string[] args)
        => RunMain(args, Console.IsInputRedirected, Console.OpenStandardInput, Console.Out, Console.Error);

    internal static int RunMain(
        string[] args,
        bool isInputRedirected,
        Func<Stream> openStandardInput,
        TextWriter stdout,
        TextWriter stderr)
    {
        if (HasHookManagementFlag(args))
        {
            return RunCli(args, stdout, stderr);
        }

        if (HasNotifyFlag(args))
        {
            return RunNotify(args, stderr);
        }

        if (HasStatusLineFlag(args))
        {
            return RunStatusLine(args, isInputRedirected, openStandardInput, stdout);
        }

        string agent = ParseAgent(args);
        bool isAntigravity = string.Equals(agent, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase);

        if (!isInputRedirected)
        {
            if (isAntigravity)
            {
                TryWriteAntigravityAck(stdout);
                return 0;
            }

            if (args.Length > 0)
            {
                stderr.WriteLine(
                    "Unrecognized arguments. Usage: Isla.Hook.exe --preview-hooks | --install-hooks | --remove-hooks | --preview-antigravity-hooks | --install-antigravity-hooks | --remove-antigravity-hooks [--settings <path>] [--hook-exe <path>] | --notify --agent <name> --status working|needs_you|done|error [--message <text>]");
                return 1;
            }

            return 0;
        }

        try
        {
            using Stream stdin = openStandardInput();
            return Run(args, stdin, stdout);
        }
        catch
        {
            if (isAntigravity)
            {
                TryWriteAntigravityAck(stdout);
            }

            // Never return a non-zero exit code to Claude Code or Antigravity.
            return 0;
        }
    }

    internal static int RunCli(string[] args, TextWriter stdout, TextWriter? stderr = null)
        => RunCliWithHost(args, stdout, stderr, Environment.ProcessPath, AppContext.BaseDirectory, File.Exists);

    internal static int RunCliWithHost(
        string[] args,
        TextWriter stdout,
        TextWriter? stderr,
        string? processPath,
        string? baseDirectory,
        Func<string, bool> fileExists)
    {
        TextWriter err = stderr ?? TextWriter.Null;

        try
        {
            HookCliAction action = HookCliAction.None;
            HookCliTarget target = HookCliTarget.Claude;
            string? settingsPath = null;
            string? hookExePath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--preview-hooks":
                        if (!TrySetAction(ref action, ref target, HookCliAction.Preview, HookCliTarget.Claude, err)) return 1;
                        break;
                    case "--install-hooks":
                        if (!TrySetAction(ref action, ref target, HookCliAction.Install, HookCliTarget.Claude, err)) return 1;
                        break;
                    case "--remove-hooks":
                        if (!TrySetAction(ref action, ref target, HookCliAction.Remove, HookCliTarget.Claude, err)) return 1;
                        break;
                    case "--preview-antigravity-hooks":
                        if (!TrySetAction(ref action, ref target, HookCliAction.Preview, HookCliTarget.Antigravity, err)) return 1;
                        break;
                    case "--install-antigravity-hooks":
                        if (!TrySetAction(ref action, ref target, HookCliAction.Install, HookCliTarget.Antigravity, err)) return 1;
                        break;
                    case "--remove-antigravity-hooks":
                        if (!TrySetAction(ref action, ref target, HookCliAction.Remove, HookCliTarget.Antigravity, err)) return 1;
                        break;
                    default:
                        if (TryReadFlagValue(args, ref i, "--settings", out string? parsedSettings, out bool missingSettingsValue))
                        {
                            if (missingSettingsValue)
                            {
                                err.WriteLine("Missing path value for --settings.");
                                return 1;
                            }

                            settingsPath = parsedSettings;
                        }
                        else if (TryReadFlagValue(args, ref i, "--hook-exe", out string? parsedHookExe, out bool missingHookExeValue))
                        {
                            if (missingHookExeValue)
                            {
                                err.WriteLine("Missing path value for --hook-exe.");
                                return 1;
                            }

                            hookExePath = parsedHookExe;
                        }
                        else
                        {
                            err.WriteLine($"Unrecognized argument '{arg}'.");
                            return 1;
                        }
                        break;
                }
            }

            if (action == HookCliAction.None)
            {
                err.WriteLine("Expected one of --preview-hooks, --install-hooks, --remove-hooks, --preview-antigravity-hooks, --install-antigravity-hooks, or --remove-antigravity-hooks.");
                return 1;
            }

            settingsPath ??= target == HookCliTarget.Antigravity
                ? GetDefaultAntigravityHooksPath()
                : GetDefaultSettingsPath();

            if (action is HookCliAction.Preview or HookCliAction.Install)
            {
                hookExePath ??= ResolveDefaultHookExePath(processPath, baseDirectory, fileExists);
                if (string.IsNullOrWhiteSpace(hookExePath))
                {
                    err.WriteLine("Could not determine Isla.Hook.exe path. Pass --hook-exe <path>.");
                    return 1;
                }
            }

            bool exists = File.Exists(settingsPath);
            if (action == HookCliAction.Remove && !exists)
            {
                return 0;
            }

            string existingJson = exists ? File.ReadAllText(settingsPath, Encoding.UTF8) : "{}";

            switch (action)
            {
                case HookCliAction.Preview:
                    stdout.WriteLine(target == HookCliTarget.Antigravity
                        ? AntigravityHooksMerger.Merge(existingJson, hookExePath!)
                        : ClaudeHooksMerger.Merge(existingJson, hookExePath!));
                    return 0;

                case HookCliAction.Install:
                {
                    string mergedJson = target == HookCliTarget.Antigravity
                        ? AntigravityHooksMerger.Merge(existingJson, hookExePath!)
                        : ClaudeHooksMerger.Merge(existingJson, hookExePath!);
                    string? parentDir = Path.GetDirectoryName(settingsPath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    if (exists)
                    {
                        File.Copy(settingsPath, settingsPath + ".bak", overwrite: true);
                    }

                    File.WriteAllText(settingsPath, mergedJson, Utf8NoBom);
                    return 0;
                }

                case HookCliAction.Remove:
                {
                    string cleanedJson = target == HookCliTarget.Antigravity
                        ? AntigravityHooksMerger.Remove(existingJson)
                        : ClaudeHooksMerger.Remove(existingJson);
                    File.Copy(settingsPath, settingsPath + ".bak", overwrite: true);
                    File.WriteAllText(settingsPath, cleanedJson, Utf8NoBom);
                    return 0;
                }

                default:
                    return 1;
            }
        }
        catch (Exception ex)
        {
            err.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static string GetDefaultSettingsPath()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude",
            "settings.json");

    internal static string GetDefaultAntigravityHooksPath()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".gemini",
            "config",
            "hooks.json");

    private static bool HasHookManagementFlag(string[] args)
    {
        foreach (string arg in args)
        {
            if (arg is "--preview-hooks" or "--install-hooks" or "--remove-hooks"
                or "--preview-antigravity-hooks" or "--install-antigravity-hooks" or "--remove-antigravity-hooks")
            {
                return true;
            }
        }

        return false;
    }

    internal static string? ResolveDefaultHookExePath(
        string? processPath,
        string? baseDirectory,
        Func<string, bool> fileExists)
    {
        if (!string.IsNullOrWhiteSpace(processPath) &&
            Path.GetFileName(processPath).Equals(HookExeFileName, StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            string candidate = Path.Combine(baseDirectory, HookExeFileName);
            if (fileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool TrySetAction(
        ref HookCliAction current,
        ref HookCliTarget currentTarget,
        HookCliAction next,
        HookCliTarget nextTarget,
        TextWriter err)
    {
        if (current != HookCliAction.None && (current != next || currentTarget != nextTarget))
        {
            err.WriteLine("Specify only one hook management action.");
            return false;
        }

        current = next;
        currentTarget = nextTarget;
        return true;
    }

    private static bool HasNotifyFlag(string[] args)
    {
        foreach (string arg in args)
        {
            if (arg == "--notify")
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasStatusLineFlag(string[] args)
    {
        foreach (string arg in args)
        {
            if (arg == "--statusline")
            {
                return true;
            }
        }

        return false;
    }

    internal static int RunStatusLine(
        string[] args,
        bool isInputRedirected,
        Func<Stream> openStandardInput,
        TextWriter stdout)
    {
        if (!isInputRedirected)
        {
            return 0;
        }

        try
        {
            string agent = ParseAgent(args);
            string pipeName = ParsePipeName(args);
            string cachePath = ParseCachePath(args);

            using Stream stdin = openStandardInput();
            string rawJson = HookFraming.ReadBoundedUtf8(stdin, HookFraming.MaxStdinBytes);
            DateTimeOffset now = DateTimeOffset.UtcNow;

            if (StatusLineParser.TryParse(agent, rawJson, now, out StatusLineLimitSnapshot? snapshot)
                && snapshot is not null)
            {
                AiLimitsCacheStore.Upsert(cachePath, snapshot);
                string pipeLine = HookFraming.BuildRateLimitsUpdatedPipeLine(snapshot.Agent, snapshot.UpdatedAt);
                HookFraming.TrySendLine(pipeName, pipeLine);

                string summary = StatusLineParser.FormatStatusLineText(snapshot);
                if (!string.IsNullOrEmpty(summary))
                {
                    stdout.WriteLine(summary);
                }
            }
        }
        catch
        {
            // Fail open: statusLine commands must never break or block the CLI TUI.
        }

        return 0;
    }

    internal static string ParseCachePath(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--cache" && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return args[i + 1];
            }

            const string prefix = "--cache=";
            if (args[i].StartsWith(prefix, StringComparison.Ordinal) && args[i].Length > prefix.Length)
            {
                string value = args[i][prefix.Length..];
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return AiLimitsCacheStore.DefaultCachePath;
    }

    internal static int RunNotify(string[] args, TextWriter stderr)
    {
        string? agent = null;
        string? status = null;
        string? sessionId = null;
        string? cwd = null;
        string? message = null;
        string pipeName = HookFraming.DefaultPipeName;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--notify")
            {
                continue;
            }

            if (TryReadFlagValue(args, ref i, "--agent", out string? parsedAgent, out bool missingAgent))
            {
                if (missingAgent)
                {
                    stderr.WriteLine("Missing value for --agent.");
                    return 1;
                }
                agent = parsedAgent;
            }
            else if (TryReadFlagValue(args, ref i, "--status", out string? parsedStatus, out bool missingStatus))
            {
                if (missingStatus)
                {
                    stderr.WriteLine("Missing value for --status.");
                    return 1;
                }
                status = parsedStatus;
            }
            else if (TryReadFlagValue(args, ref i, "--session", out string? parsedSession, out bool missingSession))
            {
                if (missingSession)
                {
                    stderr.WriteLine("Missing value for --session.");
                    return 1;
                }
                sessionId = parsedSession;
            }
            else if (TryReadFlagValue(args, ref i, "--cwd", out string? parsedCwd, out bool missingCwd))
            {
                if (missingCwd)
                {
                    stderr.WriteLine("Missing value for --cwd.");
                    return 1;
                }
                cwd = parsedCwd;
            }
            else if (TryReadFlagValue(args, ref i, "--message", out string? parsedMessage, out bool missingMessage, allowLeadingDashes: true))
            {
                if (missingMessage)
                {
                    stderr.WriteLine("Missing value for --message.");
                    return 1;
                }
                message = parsedMessage;
            }
            else if (TryReadFlagValue(args, ref i, "--pipe", out string? parsedPipe, out bool missingPipe))
            {
                if (missingPipe)
                {
                    stderr.WriteLine("Missing value for --pipe.");
                    return 1;
                }
                pipeName = parsedPipe!;
            }
            else
            {
                stderr.WriteLine($"Unrecognized argument '{arg}'.");
                return 1;
            }
        }

        string? line = HookFraming.BuildNotifyPipeLine(agent, status, sessionId, cwd, message, DateTimeOffset.UtcNow);
        if (line is null)
        {
            stderr.WriteLine("Usage: Isla.Hook.exe --notify --agent <name> --status working|needs_you|done|error [--session <id>] [--cwd <path>] [--message <text>]");
            return 1;
        }

        HookFraming.TrySendLine(pipeName, line);
        return 0;
    }

    private static bool TryReadFlagValue(
        string[] args,
        ref int index,
        string flagName,
        out string? value,
        out bool missingValue,
        bool allowLeadingDashes = false)
    {
        string arg = args[index];
        if (arg == flagName)
        {
            if (index + 1 >= args.Length ||
                string.IsNullOrWhiteSpace(args[index + 1]) ||
                (!allowLeadingDashes && args[index + 1].StartsWith("--", StringComparison.Ordinal)))
            {
                value = null;
                missingValue = true;
                return true;
            }

            index++;
            value = args[index];
            missingValue = false;
            return true;
        }

        string prefix = flagName + "=";
        if (arg.StartsWith(prefix, StringComparison.Ordinal))
        {
            string raw = arg[prefix.Length..];
            if (string.IsNullOrWhiteSpace(raw))
            {
                value = null;
                missingValue = true;
                return true;
            }

            value = raw;
            missingValue = false;
            return true;
        }

        value = null;
        missingValue = false;
        return false;
    }

    internal static int Run(
        string[] args,
        Stream stdin,
        TextWriter? stdout = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        string agent = ParseAgent(args);
        bool isAntigravity = string.Equals(agent, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase);

        try
        {
            string pipeName = ParsePipeName(args);
            string rawJson = HookFraming.ReadBoundedUtf8(stdin, HookFraming.MaxStdinBytes);

            // Desktop-session permission requests wait for the user's answer from Isla;
            // everything else keeps the fire-and-forget send below.
            // If Isla can't be reached for the two-way relay, fall through to the one-way send
            // so the session still shows "needs you".
            if (PermissionRelay.ShouldRelay(agent, rawJson, getEnvironmentVariable ?? Environment.GetEnvironmentVariable)
                && PermissionRelay.Run(rawJson, pipeName, stdout ?? Console.Out))
            {
                return 0;
            }

            string? line = isAntigravity
                ? HookFraming.BuildAntigravityPipeLine(rawJson, DateTimeOffset.UtcNow)
                : HookFraming.BuildPipeLine(rawJson, DateTimeOffset.UtcNow, agent);
            if (line is not null)
            {
                HookFraming.TrySendLine(pipeName, line);
            }
        }
        catch
        {
            // Fail open: swallow unexpected errors rather than blocking Claude Code or Antigravity.
        }
        finally
        {
            if (isAntigravity && stdout is not null)
            {
                TryWriteAntigravityAck(stdout);
            }
        }

        return 0;
    }

    private static void TryWriteAntigravityAck(TextWriter stdout)
    {
        try
        {
            stdout.WriteLine("{}");
        }
        catch
        {
            // Swallow broken stdout pipes; Antigravity must still receive exit code 0.
        }
    }

    internal static string ParseAgent(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--agent" && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return args[i + 1].Trim();
            }

            const string prefix = "--agent=";
            if (args[i].StartsWith(prefix, StringComparison.Ordinal) && args[i].Length > prefix.Length)
            {
                string value = args[i][prefix.Length..].Trim();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return HookFraming.DefaultAgent;
    }

    internal static string ParsePipeName(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--pipe" && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return args[i + 1];
            }

            const string prefix = "--pipe=";
            if (args[i].StartsWith(prefix, StringComparison.Ordinal) && args[i].Length > prefix.Length)
            {
                string value = args[i][prefix.Length..];
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return HookFraming.DefaultPipeName;
    }
}
