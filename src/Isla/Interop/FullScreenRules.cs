using System.Windows;

namespace Isla.Interop;

/// <summary>
/// Pure decision logic for "is something full-screen right now?". Kept apart
/// from the Win32 calls (<see cref="FullScreenDetector"/>) so it can be unit-tested.
/// </summary>
public static class FullScreenRules
{
    // QUERY_USER_NOTIFICATION_STATE values that mean "don't disturb me".
    private const int QUNS_BUSY = 2;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int QUNS_PRESENTATION_MODE = 4;

    // The desktop and taskbar can be "foreground" and cover the screen; they don't count.
    private static readonly HashSet<string> ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd"];

    /// <param name="isMaximized">True for a normal maximized window. With an auto-hiding
    /// taskbar those cover the whole monitor too, but they aren't full-screen.</param>
    public static bool IsFullScreen(Int32Rect foregroundPx, Int32Rect monitorPx, string foregroundClassName, bool isOwnWindow, bool isMaximized, int notificationState)
    {
        if (isOwnWindow || ShellClasses.Contains(foregroundClassName))
        {
            return false;
        }

        // Windows itself says a game/presentation is running full-screen.
        if (notificationState is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE)
        {
            return true;
        }

        // Real full-screen (F11 video, borderless game) is never in the
        // "maximized" window state, so a maximized window doesn't count.
        if (isMaximized)
        {
            return false;
        }

        // Otherwise: full-screen windows match the monitor EXACTLY. Windows that
        // merely cover it (overhanging by their invisible 8 px resize border, as
        // self-maximized apps do with an auto-hide taskbar) don't count.
        return foregroundPx.Equals(monitorPx);
    }
}
