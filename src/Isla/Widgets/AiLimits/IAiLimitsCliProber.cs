using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Isla.Hook;
using Microsoft.Win32.SafeHandles;

namespace Isla.Widgets.AiLimits;

/// <summary>
/// Runs silent, zero-prompt background CLI probes:
/// - Antigravity: <c>agy.exe models</c> (triggers <c>statusLine</c> with live 5h + weekly quota).
/// - Claude Code: <c>claude.exe auth status</c> + hidden ConPTY <c>/usage</c> (reads real 5h + weekly plan limits at $0.00 cost).
/// </summary>
public interface IAiLimitsCliProber
{
    Task<bool> ProbeAsync(string providerId, bool force = false, CancellationToken ct = default);

    bool? IsAuthLoggedIn(string providerId);

    Task<bool> SignInAsync(string providerId, CancellationToken ct = default);
}

public sealed class ProcessAiLimitsCliProber : IAiLimitsCliProber
{
    public delegate Task<(int ExitCode, string StdOut)> ProcessRunner(
        string fileName,
        string arguments,
        int timeoutMs,
        CancellationToken ct);

    public delegate Task<string> ClaudeUsageConPtyRunner(
        string claudeExePath,
        int timeoutMs,
        CancellationToken ct);

    private static readonly TimeSpan DefaultCooldown = TimeSpan.FromMinutes(2);
    private const int AntigravityTimeoutMs = 15_000;
    private const int ClaudeAuthTimeoutMs = 6_000;
    private const int ClaudeUsageConPtyTimeoutMs = 16_000;
    private const int ClaudeSignInTimeoutMs = 120_000;

    /// <summary>How long a successful "signed in" check is trusted before asking Claude again.</summary>
    private static readonly TimeSpan ClaudeAuthRecheckInterval = TimeSpan.FromMinutes(30);

    /// <summary>A successful Claude sign-in check: the plan tier it reported, and when.</summary>
    private sealed record ClaudeAuthCheck(string? PlanTier, DateTimeOffset CheckedAt);

    // Null = unknown, so the next probe runs `claude auth status`. Replaced as a whole object
    // (records are immutable), and volatile so every probe thread sees the latest one.
    private volatile ClaudeAuthCheck? claudeAuth;

    private readonly IAiStatusLineController controller;
    private readonly ProcessRunner runProcess;
    private readonly ClaudeUsageConPtyRunner runClaudeUsageConPty;
    private readonly string cachePath;
    private readonly Func<DateTimeOffset> utcNow;
    private readonly TimeSpan cooldown;
    private readonly ConcurrentDictionary<string, DateTimeOffset> lastProbeUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> authLoggedIn = new(StringComparer.OrdinalIgnoreCase);

    public ProcessAiLimitsCliProber(
        IAiStatusLineController controller,
        ProcessRunner? runProcess = null,
        ClaudeUsageConPtyRunner? runClaudeUsageConPty = null,
        string? cachePath = null,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? cooldown = null)
    {
        this.controller = controller;
        this.runProcess = runProcess ?? RunHiddenProcessAsync;
        this.runClaudeUsageConPty = runClaudeUsageConPty ?? RunClaudeUsageConPtyAsync;
        this.cachePath = cachePath ?? AiLimitsCacheStore.DefaultCachePath;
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
                // 1. Zero-prompt `claude auth status` verifies sign-in and subscription tier.
                //    It costs ~1 s, so a recent "signed in" answer is reused instead of asking
                //    again on every refresh (see ClaudeAuthRecheckInterval).
                bool? loggedIn;
                string? planTier;
                if (claudeAuth is { } known && utcNow() - known.CheckedAt < ClaudeAuthRecheckInterval)
                {
                    (loggedIn, planTier) = (true, known.PlanTier);
                }
                else
                {
                    var (_, stdout) = await runProcess(exePath, "auth status", ClaudeAuthTimeoutMs, ct).ConfigureAwait(false);
                    (loggedIn, planTier) = ParseClaudeAuthStatus(stdout);
                    if (loggedIn.HasValue)
                    {
                        authLoggedIn[providerId] = loggedIn.Value;
                    }
                    claudeAuth = loggedIn == true ? new ClaudeAuthCheck(planTier, utcNow()) : null;
                }

                // 2. When signed in, run hidden ConPTY `/usage` (zero tokens, $0.00 cost) to fetch live 5h & weekly limits.
                if (loggedIn == true)
                {
                    var usageText = await runClaudeUsageConPty(exePath, ClaudeUsageConPtyTimeoutMs, ct).ConfigureAwait(false);
                    if (ClaudeUsageOutputParser.TryParse(usageText, planTier, utcNow(), out var snapshot)
                        && snapshot is not null)
                    {
                        AiLimitsCacheStore.Upsert(cachePath, snapshot);
                    }
                    else
                    {
                        // No usage screen (expired login, CLI change...): forget the cached
                        // sign-in so the next refresh checks it properly again.
                        claudeAuth = null;
                    }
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

    /// <summary>
    /// Launches the provider's official browser sign-in flow (e.g. <c>claude auth login</c>)
    /// without requiring the user to type terminal commands.
    /// </summary>
    public async Task<bool> SignInAsync(string providerId, CancellationToken ct = default)
    {
        if (!string.Equals(providerId, HookFraming.DefaultAgent, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var exePath = controller.ResolveCliExecutablePath(providerId);
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        try
        {
            var (exitCode, _) = await runProcess(exePath, "auth login", ClaudeSignInTimeoutMs, ct).ConfigureAwait(false);
            if (exitCode == 0)
            {
                await ProbeAsync(providerId, force: true, ct).ConfigureAwait(false);
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    public static bool? ParseClaudeAuthLoggedIn(string? stdout) =>
        ParseClaudeAuthStatus(stdout).LoggedIn;

    public static (bool? LoggedIn, string? PlanTier) ParseClaudeAuthStatus(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return (null, null);
        }

        try
        {
            var clean = ClaudeUsageOutputParser.StripAnsi(stdout);
            var firstBrace = clean.IndexOf('{');
            var lastBrace = clean.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                clean = clean[firstBrace..(lastBrace + 1)];
            }

            using var doc = JsonDocument.Parse(clean);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            bool? loggedIn = null;
            if (doc.RootElement.TryGetProperty("loggedIn", out var prop)
                && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False))
            {
                loggedIn = prop.GetBoolean();
            }

            string? plan = null;
            if (doc.RootElement.TryGetProperty("subscriptionType", out var sub) && sub.ValueKind == JsonValueKind.String)
            {
                plan = sub.GetString();
            }
            else if (doc.RootElement.TryGetProperty("planTier", out var tier) && tier.ValueKind == JsonValueKind.String)
            {
                plan = tier.GetString();
            }

            return (loggedIn, string.IsNullOrWhiteSpace(plan) ? null : AiUsageFormatting.CapitalizeLabel(plan));
        }
        catch (JsonException)
        {
            return (null, null);
        }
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
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        HiddenCliEnvironment.Apply(psi.Environment);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return (-1, "");
            }

            try { process.StandardInput.Close(); } catch { }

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

    private static Task<string> RunClaudeUsageConPtyAsync(string claudeExePath, int timeoutMs, CancellationToken ct) =>
        Task.Run(() => ClaudeConPtyRunner.CaptureUsage(claudeExePath, timeoutMs, ct), ct);
}

/// <summary>
/// Parses Claude Code's built-in <c>/usage</c> terminal output into a normalized
/// <see cref="StatusLineLimitSnapshot"/> with exact UTC reset timestamps.
/// </summary>
public static partial class ClaudeUsageOutputParser
{
    private static readonly Regex OscRegex = new(@"\x1B\][^\x07\x1B]*(\x07|\x1B\\)", RegexOptions.Compiled);
    private static readonly Regex CsiRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private static readonly Regex EscRegex = new(@"\x1B[@-Z\\-_]", RegexOptions.Compiled);

    private static readonly Regex SessionHeaderRegex = new(
        @"(?:C[a-z\s]{0,2}rrent\s*ses[a-z\s]{0,2}ion|5-?hour\s*limit)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WeeklyHeaderRegex = new(
        @"(?:C[a-z\s]{0,2}rrent\s*w[a-z\s]{0,2}ek(?:\s*\([^)]*\))?|Weekly(?:\s*[·•-]\s*all\s*models)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PercentRegex = new(
        @"(?<pct>\d+(?:\.\d+)?)\s*%\s*(?<mode>used|left)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ResetsRegex = new(
        @"Resets\s+(?<phrase>[A-Za-z0-9:,\s/+\-]+?(?:\([^)]+\))?)(?=\s*(?:C[a-z\s]{0,2}rrent\s*w[a-z\s]{0,2}ek|Weekly|What's|Session|Usage|Refreshing|\n|$))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PlanRegex = new(
        @"Claude\s+(?<plan>Pro|Max|Team|Enterprise)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TimeZoneSuffixRegex = new(
        @"\((?<tz>[^)]+)\)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex MonthDayTimeRegex = new(
        @"^(?<mon>[A-Za-z]{3,9})\s+(?<day>\d{1,2})(?:\s*,|\s+at)?\s+(?<hour>\d{1,2})(?::(?<min>\d{2}))?\s*(?<ampm>am|pm)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TimeOnlyRegex = new(
        @"^(?<hour>\d{1,2})(?::(?<min>\d{2}))?\s*(?<ampm>am|pm)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WeekdayTimeRegex = new(
        @"^(?<dow>Mon|Tue|Wed|Thu|Fri|Sat|Sun)[a-z]*\s+(?<hour>\d{1,2})(?::(?<min>\d{2}))?\s*(?<ampm>am|pm)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string StripAnsi(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return "";
        }

        var s = OscRegex.Replace(raw, "");
        s = CsiRegex.Replace(s, " ");
        s = EscRegex.Replace(s, "");
        s = s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return Regex.Replace(s, @"[ \t]{2,}", " ");
    }

    public static bool TryParse(
        string rawOutput,
        string? planOverride,
        DateTimeOffset now,
        out StatusLineLimitSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return false;
        }

        var clean = StripAnsi(rawOutput);
        var fiveHour = ExtractLatestWindow(clean, SessionHeaderRegex, stopAtWeekly: true, now);
        var weekly = ExtractLatestWindow(clean, WeeklyHeaderRegex, stopAtWeekly: false, now);

        if (fiveHour is null && weekly is null)
        {
            return false;
        }

        string? plan = !string.IsNullOrWhiteSpace(planOverride)
            ? AiUsageFormatting.CapitalizeLabel(planOverride)
            : null;
        if (plan is null)
        {
            var planMatch = PlanRegex.Match(clean);
            if (planMatch.Success)
            {
                plan = AiUsageFormatting.CapitalizeLabel(planMatch.Groups["plan"].Value);
            }
        }

        snapshot = new StatusLineLimitSnapshot(
            Agent: HookFraming.DefaultAgent,
            ModelOrPlan: plan,
            FiveHour: fiveHour,
            Weekly: weekly,
            UpdatedAt: now);
        return true;
    }

    private static StatusLineLimitWindow? ExtractLatestWindow(
        string clean,
        Regex headerRegex,
        bool stopAtWeekly,
        DateTimeOffset now)
    {
        var matches = headerRegex.Matches(clean);
        if (matches.Count == 0)
        {
            return null;
        }

        // Claude redraws /usage while "Refreshing…", so the same header appears several times.
        // The newest copy has the freshest numbers but can be half drawn (cut off before its
        // "Resets …" text): then keep the most recent reset time an earlier copy showed.
        StatusLineLimitWindow? best = null;
        DateTimeOffset? lastKnownReset = null;
        foreach (Match match in matches)
        {
            var start = match.Index + match.Length;
            var maxLen = Math.Min(260, clean.Length - start);
            if (maxLen <= 0)
            {
                continue;
            }

            var slice = clean.Substring(start, maxLen);
            if (stopAtWeekly)
            {
                var nextWeekly = WeeklyHeaderRegex.Match(slice);
                if (nextWeekly.Success)
                {
                    slice = slice[..nextWeekly.Index];
                }
            }

            var pctMatch = PercentRegex.Match(slice);
            if (!pctMatch.Success || !double.TryParse(pctMatch.Groups["pct"].Value, CultureInfo.InvariantCulture, out var rawPct))
            {
                continue;
            }

            var isLeft = pctMatch.Groups["mode"].Value.Equals("left", StringComparison.OrdinalIgnoreCase);
            var usedPct = Math.Round(Math.Clamp(isLeft ? 100.0 - rawPct : rawPct, 0.0, 100.0), 4);

            DateTimeOffset? resetsAt = null;
            var resetMatch = ResetsRegex.Match(slice);
            if (resetMatch.Success)
            {
                resetsAt = ParseResetTimestamp(resetMatch.Groups["phrase"].Value.Trim(), now);
            }

            lastKnownReset = resetsAt ?? lastKnownReset;
            best = new StatusLineLimitWindow(usedPct, resetsAt ?? lastKnownReset);
        }

        return best;
    }

    public static DateTimeOffset? ParseResetTimestamp(string phrase, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(phrase))
        {
            return null;
        }

        var zone = TimeZoneInfo.Local;
        var tzMatch = TimeZoneSuffixRegex.Match(phrase);
        var core = phrase;
        if (tzMatch.Success)
        {
            var tzId = tzMatch.Groups["tz"].Value.Trim();
            core = phrase[..tzMatch.Index].Trim();
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(tzId);
            }
            catch
            {
                zone = TimeZoneInfo.Local;
            }
        }

        var nowInZone = TimeZoneInfo.ConvertTime(now, zone);

        // Pattern 1: "Dec 1, 3:59am" or "Dec 1, 4am"
        var mdMatch = MonthDayTimeRegex.Match(core);
        if (mdMatch.Success
            && TryParseMonth(mdMatch.Groups["mon"].Value, out var month)
            && int.TryParse(mdMatch.Groups["day"].Value, CultureInfo.InvariantCulture, out var day)
            && TryParse12Hour(mdMatch.Groups["hour"].Value, mdMatch.Groups["min"].Value, mdMatch.Groups["ampm"].Value, out var hour, out var minute))
        {
            var year = nowInZone.Year;
            if (TryBuildDate(year, month, day, hour, minute, out var candidate))
            {
                if (candidate < nowInZone.DateTime.AddDays(-30))
                {
                    TryBuildDate(year + 1, month, day, hour, minute, out candidate);
                }

                return ToUtcOffset(candidate, zone);
            }
        }

        // Pattern 2: "5:20pm" or "5pm"
        var timeMatch = TimeOnlyRegex.Match(core);
        if (timeMatch.Success
            && TryParse12Hour(timeMatch.Groups["hour"].Value, timeMatch.Groups["min"].Value, timeMatch.Groups["ampm"].Value, out hour, out minute))
        {
            var candidate = nowInZone.Date.AddHours(hour).AddMinutes(minute);
            if (candidate <= nowInZone.DateTime.AddMinutes(-1))
            {
                candidate = candidate.AddDays(1);
            }

            return ToUtcOffset(candidate, zone);
        }

        // Pattern 3: "Tue 4:00 AM" or "Tue 4am"
        var dowMatch = WeekdayTimeRegex.Match(core);
        if (dowMatch.Success
            && TryParseDayOfWeek(dowMatch.Groups["dow"].Value, out var targetDow)
            && TryParse12Hour(dowMatch.Groups["hour"].Value, dowMatch.Groups["min"].Value, dowMatch.Groups["ampm"].Value, out hour, out minute))
        {
            var candidate = nowInZone.Date.AddHours(hour).AddMinutes(minute);
            for (var i = 0; i < 8; i++)
            {
                if (candidate.DayOfWeek == targetDow && candidate > nowInZone.DateTime)
                {
                    return ToUtcOffset(candidate, zone);
                }
                candidate = candidate.AddDays(1);
            }
        }

        return null;
    }

    private static DateTimeOffset ToUtcOffset(DateTime localWallTime, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(localWallTime, DateTimeKind.Unspecified);
        var offset = zone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    private static bool TryBuildDate(int year, int month, int day, int hour, int minute, out DateTime result)
    {
        try
        {
            result = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            result = default;
            return false;
        }
    }

    private static bool TryParseMonth(string token, out int month)
    {
        if (DateTime.TryParseExact(token, ["MMM", "MMMM"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            month = dt.Month;
            return true;
        }

        month = 0;
        return false;
    }

    private static bool TryParse12Hour(string hourText, string minText, string amPm, out int hour24, out int minute)
    {
        hour24 = 0;
        minute = 0;
        if (!int.TryParse(hourText, CultureInfo.InvariantCulture, out var h) || h is < 1 or > 12)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(minText) && (!int.TryParse(minText, CultureInfo.InvariantCulture, out minute) || minute is < 0 or > 59))
        {
            return false;
        }

        var isPm = amPm.Equals("pm", StringComparison.OrdinalIgnoreCase);
        hour24 = (h % 12) + (isPm ? 12 : 0);
        return true;
    }

    private static bool TryParseDayOfWeek(string dow, out DayOfWeek result)
    {
        switch (dow.ToLowerInvariant())
        {
            case "sun": result = DayOfWeek.Sunday; return true;
            case "mon": result = DayOfWeek.Monday; return true;
            case "tue": result = DayOfWeek.Tuesday; return true;
            case "wed": result = DayOfWeek.Wednesday; return true;
            case "thu": result = DayOfWeek.Thursday; return true;
            case "fri": result = DayOfWeek.Friday; return true;
            case "sat": result = DayOfWeek.Saturday; return true;
            default: result = default; return false;
        }
    }
}

/// <summary>
/// Launches <c>claude.exe</c> inside an invisible Windows ConPTY pseudo-console rooted in Isla's
/// dedicated empty probe directory (<c>%APPDATA%\Isla\claude-probe</c>), sends <c>/usage</c>,
/// captures the rendered usage screen, and cleanly terminates the child process tree.
/// </summary>
internal static class ClaudeConPtyRunner
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateSuspended = 0x00000004;
    private const int StartfUseShowWindow = 0x00000001;
    private const int StartfUseStdHandles = 0x00000100;
    private const short SwHide = 0;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private static readonly IntPtr ProcThreadAttributePseudoConsole = (IntPtr)0x00020016;

    public static string CaptureUsage(string claudeExePath, int timeoutMs, CancellationToken ct)
    {
        var probeDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Isla",
            "claude-probe");
        Directory.CreateDirectory(probeDir);

        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0))
        {
            return "";
        }

        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0))
        {
            inRead.Dispose();
            inWrite.Dispose();
            return "";
        }

        IntPtr hPC = IntPtr.Zero;
        IntPtr attrList = IntPtr.Zero;
        IntPtr envBlock = IntPtr.Zero;
        IntPtr hJob = IntPtr.Zero;
        var pi = new PROCESS_INFORMATION();
        var sb = new StringBuilder();

        try
        {
            int hr = CreatePseudoConsole(new COORD { X = 120, Y = 40 }, inRead, outWrite, 0, out hPC);
            inRead.Dispose();
            outWrite.Dispose();
            if (hr != 0)
            {
                return "";
            }

            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attrList = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref size))
            {
                return "";
            }

            if (!UpdateProcThreadAttribute(attrList, 0, ProcThreadAttributePseudoConsole, hPC, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
            {
                return "";
            }

            var si = new STARTUPINFOEX
            {
                StartupInfo = new STARTUPINFO
                {
                    cb = Marshal.SizeOf<STARTUPINFOEX>(),
                    dwFlags = StartfUseStdHandles | StartfUseShowWindow,
                    wShowWindow = SwHide,
                },
                lpAttributeList = attrList,
            };

            // Prevent Claude Code from booting user MCP servers (cmd.exe / node / batch scripts) during a /usage check.
            var emptyMcpPath = Path.Combine(probeDir, "empty-mcp.json");
            try
            {
                if (!File.Exists(emptyMcpPath))
                {
                    File.WriteAllText(emptyMcpPath, "{\"mcpServers\":{}}");
                }
            }
            catch
            {
            }

            // Turn every hook off for the probe (see ClaudeProbeLaunch for why).
            var probeSettingsPath = Path.Combine(probeDir, "probe-settings.json");
            try
            {
                if (!File.Exists(probeSettingsPath) || File.ReadAllText(probeSettingsPath) != ClaudeProbeLaunch.ProbeSettingsJson)
                {
                    File.WriteAllText(probeSettingsPath, ClaudeProbeLaunch.ProbeSettingsJson);
                }
            }
            catch
            {
            }

            hJob = CreateKillOnCloseJob();
            envBlock = BuildUnicodeEnvironmentBlock();
            var cmdLine = ClaudeProbeLaunch.BuildCommandLine(
                claudeExePath,
                File.Exists(emptyMcpPath) ? emptyMcpPath : null,
                File.Exists(probeSettingsPath) ? probeSettingsPath : null);
            if (!CreateProcessW(
                null,
                cmdLine,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                ExtendedStartupInfoPresent | CreateUnicodeEnvironment | CreateSuspended,
                envBlock,
                probeDir,
                ref si,
                out pi))
            {
                return "";
            }

            if (hJob != IntPtr.Zero)
            {
                AssignProcessToJobObject(hJob, pi.hProcess);
            }
            ResumeThread(pi.hThread);

            using var readStream = new FileStream(outRead, FileAccess.Read);
            using var writeStream = new FileStream(inWrite, FileAccess.Write);

            _ = Task.Run(() =>
            {
                var buf = new byte[4096];
                try
                {
                    int n;
                    while ((n = readStream.Read(buf, 0, buf.Length)) > 0)
                    {
                        var chunk = Encoding.UTF8.GetString(buf, 0, n);
                        lock (sb) sb.Append(chunk);
                    }
                }
                catch
                {
                }
            }, CancellationToken.None);

            void Send(string text)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                writeStream.Write(bytes, 0, bytes.Length);
                writeStream.Flush();
            }

            var sw = Stopwatch.StartNew();
            var handledTheme = false;
            var handledSecurity = false;
            var handledTrust = false;
            var sentUsage = false;
            var sentSecondEnter = false;
            long firstUsageSeenAtMs = -1;

            while (sw.ElapsedMilliseconds < timeoutMs && !ct.IsCancellationRequested)
            {
                string snapshot;
                lock (sb) snapshot = ClaudeUsageOutputParser.StripAnsi(sb.ToString());

                if (!handledTheme && snapshot.Contains("Choose the text style", StringComparison.OrdinalIgnoreCase))
                {
                    Send("\r");
                    handledTheme = true;
                    Thread.Sleep(400);
                    continue;
                }

                if (!handledSecurity && snapshot.Contains("Press Enter to continue", StringComparison.OrdinalIgnoreCase))
                {
                    Send("\r");
                    handledSecurity = true;
                    Thread.Sleep(400);
                    continue;
                }

                if (!handledTrust && snapshot.Contains("Yes, I trust this folder", StringComparison.OrdinalIgnoreCase))
                {
                    // Trust ONLY Isla's dedicated empty %APPDATA%\Isla\claude-probe directory.
                    Thread.Sleep(350);
                    Send("\x1b[B");
                    Thread.Sleep(200);
                    Send("\r");
                    handledTrust = true;
                    Thread.Sleep(1200);
                    continue;
                }

                var promptReady = snapshot.Contains("Try \"", StringComparison.OrdinalIgnoreCase)
                    || snapshot.Contains("shortcuts", StringComparison.OrdinalIgnoreCase)
                    || snapshot.Contains("auto mode", StringComparison.OrdinalIgnoreCase)
                    || snapshot.Contains("/effort", StringComparison.OrdinalIgnoreCase);

                if (!sentUsage && (promptReady || sw.ElapsedMilliseconds >= 4500))
                {
                    Thread.Sleep(300);
                    Send("/usage");
                    Thread.Sleep(450);
                    Send("\r");
                    sentUsage = true;
                }
                else if (sentUsage && !sentSecondEnter && sw.ElapsedMilliseconds >= 7000)
                {
                    if (!snapshot.Contains("Current week", StringComparison.OrdinalIgnoreCase)
                        && !snapshot.Contains("% used", StringComparison.OrdinalIgnoreCase)
                        && !snapshot.Contains("% left", StringComparison.OrdinalIgnoreCase))
                    {
                        Send("\r");
                    }
                    sentSecondEnter = true;
                }

                if (sentUsage
                    && snapshot.Contains("Current week", StringComparison.OrdinalIgnoreCase)
                    && (snapshot.Contains("% used", StringComparison.OrdinalIgnoreCase) || snapshot.Contains("% left", StringComparison.OrdinalIgnoreCase)))
                {
                    if (firstUsageSeenAtMs < 0)
                    {
                        firstUsageSeenAtMs = sw.ElapsedMilliseconds;
                    }

                    // Claude redraws the screen while refreshing; stopping mid-redraw cut off the
                    // weekly "Resets …" text. Wait until the newest weekly line has its reset time,
                    // then give "Refreshing usage…" ~1.2s for fresh numbers. If no reset time shows
                    // up (it isn't always printed), stop after 4s as before rather than stalling.
                    var lastWeekly = snapshot.LastIndexOf("Current week", StringComparison.OrdinalIgnoreCase);
                    var weeklyHasReset = lastWeekly >= 0
                        && snapshot.IndexOf("Resets", lastWeekly, StringComparison.OrdinalIgnoreCase) > lastWeekly;
                    var waited = sw.ElapsedMilliseconds - firstUsageSeenAtMs;
                    if ((weeklyHasReset && waited >= 1200) || waited >= 4000)
                    {
                        break;
                    }
                }

                Thread.Sleep(150);
            }

            lock (sb) return sb.ToString();
        }
        finally
        {
            if (hJob != IntPtr.Zero) CloseHandle(hJob);
            if (pi.hProcess != IntPtr.Zero)
            {
                try { TerminateProcess(pi.hProcess, 0); } catch { }
                CloseHandle(pi.hProcess);
            }
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (hPC != IntPtr.Zero) ClosePseudoConsole(hPC);
            if (attrList != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attrList);
                Marshal.FreeHGlobal(attrList);
            }
            if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
            inWrite.Dispose();
            outRead.Dispose();
        }
    }

    private static IntPtr CreateKillOnCloseJob()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose,
            },
        };

        var length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(length);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, ptr, (uint)length))
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        return job;
    }

    private static IntPtr BuildUnicodeEnvironmentBlock()
    {
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string k && entry.Value is string v)
            {
                env[k] = v;
            }
        }

        ClaudeProbeLaunch.ApplyProbeEnvironment(env);

        var sb = new StringBuilder();
        foreach (var (k, v) in env)
        {
            sb.Append(k).Append('=').Append(v).Append('\0');
        }
        sb.Append('\0');

        var bytes = Encoding.Unicode.GetBytes(sb.ToString());
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD { public short X; public short Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(COORD size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr Attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOEX lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInformationClass, IntPtr lpJobObjectInformation, uint cbJobObjectInformationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
