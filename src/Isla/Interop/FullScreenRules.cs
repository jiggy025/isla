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

    public static bool IsFullScreen(Int32Rect foregroundPx, Int32Rect monitorPx, string foregroundClassName, bool isOwnWindow, int notificationState)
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

        // Otherwise: does the foreground window cover the whole monitor?
        // (A maximized window stops at the taskbar, so it doesn't.)
        return foregroundPx.X <= monitorPx.X
            && foregroundPx.Y <= monitorPx.Y
            && foregroundPx.X + foregroundPx.Width >= monitorPx.X + monitorPx.Width
            && foregroundPx.Y + foregroundPx.Height >= monitorPx.Y + monitorPx.Height;
    }
}
