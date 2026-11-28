using Isla.Interop;

namespace Isla.Widgets.General;

/// <summary>
/// Pure eligibility filter for top-level desktop windows tracked by General Space.
/// </summary>
public static class RecentAppWindowFilter
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Progman",
        "WorkerW",
        "ApplicationManager_DesktopShellWindow",
        "Windows.UI.Core.CoreWindow",
    };

    public static bool ShouldInclude(
        bool visible,
        bool cloaked,
        long exStyle,
        int width,
        int height,
        uint processId,
        uint selfProcessId,
        string className,
        string processName)
    {
        if (!visible || cloaked)
        {
            return false;
        }

        if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
        {
            return false;
        }

        if (width <= 0 || height <= 0)
        {
            return false;
        }

        if (processId == 0 || processId == selfProcessId)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(className) && ShellClasses.Contains(className))
        {
            return false;
        }

        var trimmedProcess = processName.Trim();
        if (string.Equals(trimmedProcess, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmedProcess, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}
