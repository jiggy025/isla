using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Isla.Interop;
using Isla.Widgets.Launcher;

namespace Isla.Widgets.General;

/// <summary>
/// Event-driven Win32 window tracker that snapshots open desktop windows once at startup
/// and stays current via <c>SetWinEventHook(EVENT_SYSTEM_FOREGROUND)</c> with zero polling.
/// </summary>
public sealed class Win32RecentAppsTracker : IRecentAppsTracker, IDisposable
{
    private const uint WindowIconTimeoutMs = 150;

    private static readonly IntPtr[] IconMessageKinds =
    [
        NativeMethods.ICON_BIG,
        NativeMethods.ICON_SMALL2,
        NativeMethods.ICON_SMALL,
    ];

    private readonly ErrorLog log;
    private readonly uint selfProcessId = (uint)Environment.ProcessId;
    private readonly object gate = new();
    private readonly Dictionary<IntPtr, RecentAppInfo> windowsByHwnd = new();
    private readonly Dictionary<string, CachedExeInfo> exeCache = new(StringComparer.OrdinalIgnoreCase);

    // Pinned on the instance so GC cannot collect the callback while SetWinEventHook is active.
    private readonly NativeMethods.WinEventDelegate winEventCallback;

    private IntPtr hook;
    private bool disposed;
    private DateTimeOffset lastAssignedTimestamp;
    private IReadOnlyList<RecentAppInfo> current = Array.Empty<RecentAppInfo>();

    public Win32RecentAppsTracker(ErrorLog log)
    {
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        winEventCallback = OnWinEvent;

        SnapshotOpenWindows();

        hook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            winEventCallback,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        if (hook == IntPtr.Zero)
        {
            log.Append(new InvalidOperationException("SetWinEventHook failed to register EVENT_SYSTEM_FOREGROUND."));
        }
    }

    public IReadOnlyList<RecentAppInfo> Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    public event EventHandler? Changed;

    public void PruneClosedWindows()
    {
        List<IntPtr> candidates;
        lock (gate)
        {
            if (disposed || windowsByHwnd.Count == 0)
            {
                return;
            }

            candidates = [.. windowsByHwnd.Keys];
        }

        var dead = new List<IntPtr>();
        foreach (var hwnd in candidates)
        {
            if (!NativeMethods.IsWindow(hwnd))
            {
                dead.Add(hwnd);
            }
        }

        if (dead.Count == 0)
        {
            return;
        }

        var removedAny = false;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            foreach (var hwnd in dead)
            {
                if (windowsByHwnd.Remove(hwnd))
                {
                    removedAny = true;
                }
            }

            if (removedAny)
            {
                current = BuildCurrentSnapshotLocked();
            }
        }

        if (removedAny)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public IntPtr? FindBestClaudeHostWindow(string? projectName)
    {
        List<RecentAppInfo> mruWindows;
        lock (gate)
        {
            if (windowsByHwnd.Count == 0)
            {
                return null;
            }

            mruWindows = windowsByHwnd.Values
                .OrderByDescending(static w => w.LastFocusedAt)
                .ToList();
        }

        var needle = string.IsNullOrWhiteSpace(projectName) ? null : projectName.Trim();
        IntPtr? fallbackHost = null;

        foreach (var entry in mruWindows)
        {
            if (!AppTileMatcher.IsClaudeHost(entry.ProcessName))
            {
                continue;
            }

            if (!NativeMethods.IsWindow(entry.Hwnd))
            {
                continue;
            }

            fallbackHost ??= entry.Hwnd;

            if (needle is null)
            {
                return fallbackHost;
            }

            var liveTitle = GetWindowTitle(entry.Hwnd);
            var title = string.IsNullOrEmpty(liveTitle) ? entry.WindowTitle : liveTitle;
            if (title.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Hwnd;
            }
        }

        return fallbackHost;
    }

    public void Dispose()
    {
        IntPtr hookToUnhook;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            hookToUnhook = hook;
            hook = IntPtr.Zero;
        }

        if (hookToUnhook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(hookToUnhook);
        }
    }

    private void SnapshotOpenWindows()
    {
        var baseTime = DateTimeOffset.UtcNow;
        var discovered = new List<RecentAppInfo>();
        var rank = 0;

        NativeMethods.EnumWindowsProc enumProc = (hwnd, _) =>
        {
            try
            {
                var focusedAt = baseTime - TimeSpan.FromMilliseconds(rank);
                if (TryInspectWindow(hwnd, focusedAt, out var info) && info is not null)
                {
                    discovered.Add(info);
                    rank++;
                }
            }
            catch (Exception ex)
            {
                log.Append(ex);
            }

            return true;
        };

        NativeMethods.EnumWindows(enumProc, IntPtr.Zero);
        GC.KeepAlive(enumProc);

        var foreground = ResolveRootWindow(NativeMethods.GetForegroundWindow());
        var foregroundTime = baseTime.AddMilliseconds(1);

        lock (gate)
        {
            foreach (var info in discovered)
            {
                windowsByHwnd[info.Hwnd] = info;
            }

            if (foreground != IntPtr.Zero)
            {
                if (windowsByHwnd.TryGetValue(foreground, out var existing))
                {
                    windowsByHwnd[foreground] = existing with { LastFocusedAt = foregroundTime };
                }
                else if (TryInspectWindow(foreground, foregroundTime, out var fgInfo) && fgInfo is not null)
                {
                    windowsByHwnd[foreground] = fgInfo;
                }
            }

            lastAssignedTimestamp = foregroundTime;
            current = BuildCurrentSnapshotLocked();
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        try
        {
            if (disposed || eventType != NativeMethods.EVENT_SYSTEM_FOREGROUND || hwnd == IntPtr.Zero || idObject != 0)
            {
                return;
            }

            var rootHwnd = ResolveRootWindow(hwnd);
            if (rootHwnd == IntPtr.Zero)
            {
                return;
            }

            var focusedAt = NextTimestamp();
            if (!TryInspectWindow(rootHwnd, focusedAt, out var info) || info is null)
            {
                return;
            }

            lock (gate)
            {
                if (disposed)
                {
                    return;
                }

                windowsByHwnd[rootHwnd] = info;
                current = BuildCurrentSnapshotLocked();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
    }

    private DateTimeOffset NextTimestamp()
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (now <= lastAssignedTimestamp)
            {
                now = lastAssignedTimestamp.AddTicks(1);
            }

            lastAssignedTimestamp = now;
            return now;
        }
    }

    private IReadOnlyList<RecentAppInfo> BuildCurrentSnapshotLocked()
    {
        if (windowsByHwnd.Count == 0)
        {
            return Array.Empty<RecentAppInfo>();
        }

        var ordered = windowsByHwnd.Values
            .OrderByDescending(static w => w.LastFocusedAt)
            .ToList();

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var deduplicated = new List<RecentAppInfo>(ordered.Count);

        foreach (var entry in ordered)
        {
            var key = AppTileMatcher.CanonicalKey(entry.DisplayName, null, entry.ProcessName);
            if (seenKeys.Add(key))
            {
                deduplicated.Add(entry);
            }
        }

        return deduplicated.AsReadOnly();
    }

    private bool TryInspectWindow(IntPtr hwnd, DateTimeOffset focusedAt, out RecentAppInfo? info)
    {
        info = null;
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        var visible = NativeMethods.IsWindowVisible(hwnd);
        if (!visible)
        {
            return false;
        }

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
        {
            return false;
        }

        var cloaked = IsWindowCloaked(hwnd);
        if (cloaked)
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == selfProcessId)
        {
            return false;
        }

        var className = GetWindowClassName(hwnd);
        var (exePath, processName) = TryGetProcessInfo(pid);

        if (IsApplicationFrameHost(processName) && TryFindCoreWindowChildPid(hwnd, pid, out var childPid))
        {
            pid = childPid;
            (exePath, processName) = TryGetProcessInfo(pid);
        }

        if (!RecentAppWindowFilter.ShouldInclude(
                visible,
                cloaked,
                exStyle,
                width,
                height,
                pid,
                selfProcessId,
                className,
                processName))
        {
            return false;
        }

        var windowTitle = GetWindowTitle(hwnd);
        var (displayName, icon) = ResolveExeMetadataAndIcon(hwnd, exePath, processName);

        info = new RecentAppInfo(
            hwnd,
            exePath,
            processName,
            displayName,
            windowTitle,
            focusedAt,
            icon);
        return true;
    }

    private (string DisplayName, ImageSource? Icon) ResolveExeMetadataAndIcon(
        IntPtr hwnd,
        string exePath,
        string processName)
    {
        var cacheKey = NormalizeExeKey(exePath);
        string? displayName = null;
        ImageSource? icon = null;
        var exeIconChecked = false;

        if (cacheKey.Length > 0)
        {
            lock (gate)
            {
                if (exeCache.TryGetValue(cacheKey, out var cached))
                {
                    displayName = cached.DisplayName;
                    icon = cached.Icon;
                    exeIconChecked = cached.ExeIconChecked;
                }
            }
        }

        if (displayName is null)
        {
            displayName = ReadFriendlyName(exePath, processName);
        }

        if (icon is null && !exeIconChecked && !string.IsNullOrWhiteSpace(exePath))
        {
            icon = TryGetExeIcon(exePath);
            exeIconChecked = true;
        }

        icon ??= TryGetWindowIcon(hwnd);

        if (cacheKey.Length > 0)
        {
            lock (gate)
            {
                if (!exeCache.TryGetValue(cacheKey, out var existing) || (existing.Icon is null && icon is not null))
                {
                    exeCache[cacheKey] = new CachedExeInfo(displayName, icon ?? existing?.Icon, exeIconChecked);
                }
            }
        }

        return (displayName, icon);
    }

    private static string ReadFriendlyName(string exePath, string processName)
    {
        string? fileDescription = null;
        string? productName = null;

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            try
            {
                var version = FileVersionInfo.GetVersionInfo(exePath);
                fileDescription = version.FileDescription;
                productName = version.ProductName;
            }
            catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or ArgumentException or IOException)
            {
                // Executable removed or protected; FriendlyName falls back to processName.
            }
        }

        return AppTileMatcher.FriendlyName(fileDescription, productName, processName);
    }

    private static ImageSource? TryGetExeIcon(string exePath)
    {
        try
        {
            return IconProvider.GetIcon(exePath);
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            return null;
        }
    }

    private static ImageSource? TryGetWindowIcon(IntPtr hwnd)
    {
        var sharedIcon = QueryWindowIconHandle(hwnd);
        if (sharedIcon == IntPtr.Zero)
        {
            return null;
        }

        // WM_GETICON and GetClassLongPtr return shared handles owned by the window/class.
        // CopyIcon creates a handle we own so we can safely convert and DestroyIcon it.
        var ownedCopy = NativeMethods.CopyIcon(sharedIcon);
        if (ownedCopy == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                ownedCopy,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(ownedCopy);
        }
    }

    private static IntPtr QueryWindowIconHandle(IntPtr hwnd)
    {
        foreach (var iconKind in IconMessageKinds)
        {
            if (NativeMethods.SendMessageTimeout(
                    hwnd,
                    NativeMethods.WM_GETICON,
                    iconKind,
                    IntPtr.Zero,
                    NativeMethods.SMTO_ABORTIFHUNG,
                    WindowIconTimeoutMs,
                    out var result) != IntPtr.Zero
                && result != IntPtr.Zero)
            {
                return result;
            }
        }

        var classIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICON);
        if (classIcon != IntPtr.Zero)
        {
            return classIcon;
        }

        return NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICONSM);
    }

    private static IntPtr ResolveRootWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        return root != IntPtr.Zero ? root : hwnd;
    }

    private static bool IsWindowCloaked(IntPtr hwnd) =>
        NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0
        && cloaked != 0;

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        var len = NativeMethods.GetClassName(hwnd, buffer, buffer.Capacity);
        return len > 0 ? buffer.ToString() : string.Empty;
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var length = NativeMethods.GetWindowTextLength(hwnd);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new StringBuilder(length + 1);
        var copied = NativeMethods.GetWindowText(hwnd, buffer, buffer.Capacity);
        return copied > 0 ? buffer.ToString() : string.Empty;
    }

    private static (string ExePath, string ProcessName) TryGetProcessInfo(uint pid)
    {
        var hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == IntPtr.Zero)
        {
            return (string.Empty, string.Empty);
        }

        try
        {
            var exePath = QueryProcessImagePath(hProcess);
            var processName = string.IsNullOrEmpty(exePath)
                ? string.Empty
                : Path.GetFileNameWithoutExtension(exePath);
            return (exePath, processName);
        }
        finally
        {
            NativeMethods.CloseHandle(hProcess);
        }
    }

    private static string QueryProcessImagePath(IntPtr hProcess)
    {
        var capacity = 1024;
        while (capacity <= 32768)
        {
            var buffer = new StringBuilder(capacity);
            var size = (uint)capacity;
            if (NativeMethods.QueryFullProcessImageName(hProcess, 0, buffer, ref size))
            {
                return buffer.ToString();
            }

            if (Marshal.GetLastWin32Error() != NativeMethods.ERROR_INSUFFICIENT_BUFFER)
            {
                return string.Empty;
            }

            capacity *= 2;
        }

        return string.Empty;
    }

    private static bool IsApplicationFrameHost(string processName) =>
        string.Equals(processName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(processName, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    private static bool TryFindCoreWindowChildPid(IntPtr parentHwnd, uint hostPid, out uint childPid)
    {
        uint foundPid = 0;
        NativeMethods.EnumWindowsProc childProc = (childHwnd, _) =>
        {
            var className = GetWindowClassName(childHwnd);
            if (!string.Equals(className, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            NativeMethods.GetWindowThreadProcessId(childHwnd, out var candidatePid);
            if (candidatePid != 0 && candidatePid != hostPid)
            {
                foundPid = candidatePid;
                return false;
            }

            return true;
        };

        NativeMethods.EnumChildWindows(parentHwnd, childProc, IntPtr.Zero);
        GC.KeepAlive(childProc);
        childPid = foundPid;
        return foundPid != 0;
    }

    private static string NormalizeExeKey(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(exePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return exePath.Trim();
        }
    }

    private sealed record CachedExeInfo(string DisplayName, ImageSource? Icon, bool ExeIconChecked);
}
