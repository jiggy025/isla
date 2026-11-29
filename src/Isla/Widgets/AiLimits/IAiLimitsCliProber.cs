using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Isla.Hook;

namespace Isla.Widgets.AiLimits;

/// <summary>
/// Runs silent, zero-prompt background CLI probes (such as <c>agy.exe models</c> to trigger
/// Antigravity's <c>statusLine</c> quota update and <c>claude.exe auth status</c> to detect
/// whether Claude Code is signed in).
/// </summary>
public interface IAiLimitsCliProber
{
    Task<bool> ProbeAsync(string providerId, bool force = false, CancellationToken ct = default);

    bool? IsAuthLoggedIn(string providerId);
}

public sealed class ProcessAiLimitsCliProber : IAiLimitsCliProber
{
    public delegate Task<(int ExitCode, string StdOut)> ProcessRunner(
        string fileName,
        string arguments,
        int timeoutMs,
        CancellationToken ct);

    private static readonly TimeSpan DefaultCooldown = TimeSpan.FromMinutes(2);
    private const int AntigravityTimeoutMs = 15_000;
    private const int ClaudeAuthTimeoutMs = 6_000;

    private readonly IAiStatusLineController controller;
    private readonly ProcessRunner runProcess;
    private readonly Func<DateTimeOffset> utcNow;
    private readonly TimeSpan cooldown;
    private readonly ConcurrentDictionary<string, DateTimeOffset> lastProbeUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> authLoggedIn = new(StringComparer.OrdinalIgnoreCase);

    public ProcessAiLimitsCliProber(
        IAiStatusLineController controller,
        ProcessRunner? runProcess = null,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? cooldown = null)
    {
        this.controller = controller;
        this.runProcess = runProcess ?? RunHiddenProcessAsync;
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        this.cooldown = cooldown ?? DefaultCooldown;
    }

    public bool? IsAuthLoggedIn(string providerId) =>
        authLoggedIn.TryGetValue(providerId, out var loggedIn) ? loggedIn : null;

    public async Task<bool> ProbeAsync(string providerId, bool force = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return false;
        }

        var isAntigravity = string.Equals(providerId, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase);
        var isClaude = string.Equals(providerId, HookFraming.DefaultAgent, StringComparison.OrdinalIgnoreCase);
        if (!isAntigravity && !isClaude)
        {
            return false;
        }

        if (!controller.IsConnected(providerId))
        {
            return false;
        }

        var exePath = controller.ResolveCliExecutablePath(providerId);
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        var now = utcNow();
        if (!force && lastProbeUtc.TryGetValue(providerId, out var last) && (now - last) < cooldown)
        {
            return false;
        }

        if (!inFlight.TryAdd(providerId, 0))
        {
            return false;
        }

        try
        {
            if (isAntigravity)
            {
                // Official zero-prompt `agy models` fetches model metadata and triggers agy's
                // statusLine hook with live 5h + weekly quota without consuming any prompt quota.
                await runProcess(exePath, "models", AntigravityTimeoutMs, ct).ConfigureAwait(false);
            }
            else if (isClaude)
            {
                // Official zero-prompt `claude auth status` checks whether the CLI is signed in.
                var (_, stdout) = await runProcess(exePath, "auth status", ClaudeAuthTimeoutMs, ct).ConfigureAwait(false);
                var parsed = ParseClaudeAuthLoggedIn(stdout);
                if (parsed.HasValue)
                {
                    authLoggedIn[providerId] = parsed.Value;
                }
            }

            lastProbeUtc[providerId] = utcNow();
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            inFlight.TryRemove(providerId, out _);
        }
    }

    public static bool? ParseClaudeAuthLoggedIn(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("loggedIn", out var prop)
                && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False))
            {
                return prop.GetBoolean();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static async Task<(int ExitCode, string StdOut)> RunHiddenProcessAsync(
        string fileName,
        string arguments,
        int timeoutMs,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(1000, timeoutMs));

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return (-1, "");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            return (process.ExitCode, stdout);
        }
        catch
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }

            return (-1, "");
        }
    }
}
