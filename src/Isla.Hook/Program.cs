using System.Text;

namespace Isla.Hook;

/// <summary>
/// Entry point invoked by Claude Code hooks. Reads hook JSON from stdin,
/// forwards a compact line to Isla's named pipe, and always exits 0 so
/// Claude Code is never blocked (exit code 2 blocks prompts/tools).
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

        if (!isInputRedirected)
        {
            if (args.Length > 0)
            {
                stderr.WriteLine(
                    "Unrecognized arguments. Usage: Isla.Hook.exe --preview-hooks | --install-hooks | --remove-hooks [--settings <path>] [--hook-exe <path>]");
                return 1;
            }

            return 0;
        }

        try
        {
            using Stream stdin = openStandardInput();
            return Run(args, stdin);
        }
        catch
        {
            // Never return a non-zero exit code to Claude Code.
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
            string? settingsPath = null;
            string? hookExePath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--preview-hooks":
                        if (!TrySetAction(ref action, HookCliAction.Preview, err)) return 1;
                        break;
                    case "--install-hooks":
                        if (!TrySetAction(ref action, HookCliAction.Install, err)) return 1;
                        break;
                    case "--remove-hooks":
                        if (!TrySetAction(ref action, HookCliAction.Remove, err)) return 1;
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
                err.WriteLine("Expected one of --preview-hooks, --install-hooks, or --remove-hooks.");
                return 1;
            }

            settingsPath ??= GetDefaultSettingsPath();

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
                    stdout.WriteLine(ClaudeHooksMerger.Merge(existingJson, hookExePath!));
                    return 0;

                case HookCliAction.Install:
                {
                    string mergedJson = ClaudeHooksMerger.Merge(existingJson, hookExePath!);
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
                    string cleanedJson = ClaudeHooksMerger.Remove(existingJson);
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

    private static bool HasHookManagementFlag(string[] args)
    {
        foreach (string arg in args)
        {
            if (arg is "--preview-hooks" or "--install-hooks" or "--remove-hooks")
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

    private static bool TrySetAction(ref HookCliAction current, HookCliAction next, TextWriter err)
    {
        if (current != HookCliAction.None && current != next)
        {
            err.WriteLine("Specify only one of --preview-hooks, --install-hooks, or --remove-hooks.");
            return false;
        }

        current = next;
        return true;
    }

    private static bool TryReadFlagValue(
        string[] args,
        ref int index,
        string flagName,
        out string? value,
        out bool missingValue)
    {
        string arg = args[index];
        if (arg == flagName)
        {
            if (index + 1 >= args.Length ||
                string.IsNullOrWhiteSpace(args[index + 1]) ||
                args[index + 1].StartsWith("--", StringComparison.Ordinal))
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

    internal static int Run(string[] args, Stream stdin)
    {
        try
        {
            string pipeName = ParsePipeName(args);
            string rawJson = HookFraming.ReadBoundedUtf8(stdin, HookFraming.MaxStdinBytes);
            string? line = HookFraming.BuildPipeLine(rawJson, DateTimeOffset.UtcNow);
            if (line is not null)
            {
                HookFraming.TrySendLine(pipeName, line);
            }
        }
        catch
        {
            // Fail open: swallow unexpected errors rather than blocking Claude Code.
        }

        return 0;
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
