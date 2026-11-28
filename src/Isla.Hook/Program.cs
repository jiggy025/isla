namespace Isla.Hook;

/// <summary>
/// Entry point invoked by Claude Code hooks. Reads hook JSON from stdin,
/// forwards a compact line to Isla's named pipe, and always exits 0 so
/// Claude Code is never blocked (exit code 2 blocks prompts/tools).
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            // Hook-management flags (--preview-hooks / --install-hooks / --remove-hooks)
            // will be handled here before falling through to stdin pipe forwarding.
            if (!Console.IsInputRedirected)
            {
                return 0;
            }

            using Stream stdin = Console.OpenStandardInput();
            return Run(args, stdin);
        }
        catch
        {
            // Never return a non-zero exit code to Claude Code.
            return 0;
        }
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
