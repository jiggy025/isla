using System.Text;
using System.Windows;
using static Isla.Interop.NativeMethods;

namespace Isla.Interop;

/// <summary>Gathers the live Win32 facts and hands them to <see cref="FullScreenRules"/>.</summary>
public static class FullScreenDetector
{
    public static bool IsForegroundFullScreen(MonitorInfo monitor, IntPtr ownHwnd)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || !GetWindowRect(fg, out var r))
        {
            return false;
        }

        var className = new StringBuilder(256);
        GetClassName(fg, className, className.Capacity);

        var isOwn = GetAncestor(fg, GA_ROOT) == ownHwnd || fg == ownHwnd;
        var state = SHQueryUserNotificationState(out var s) == 0 ? s : 0;

        return FullScreenRules.IsFullScreen(
            new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top),
            monitor.BoundsPx,
            className.ToString(),
            isOwn,
            IsZoomed(fg),
            state);
    }
}
