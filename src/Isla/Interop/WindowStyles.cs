using static Isla.Interop.NativeMethods;

namespace Isla.Interop;

/// <summary>
/// Tweaks the island window's "extended styles", which WPF doesn't expose:
/// <list type="bullet">
/// <item>WS_EX_TOOLWINDOW: hidden from the taskbar and Alt+Tab.</item>
/// <item>WS_EX_NOACTIVATE: clicking it doesn't steal keyboard focus from your app.</item>
/// </list>
/// </summary>
public static class WindowStyles
{
    public static void MakeToolWindow(IntPtr hwnd)
    {
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        style = (style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    public static void SetNoActivate(IntPtr hwnd, bool on)
    {
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        style = on ? style | WS_EX_NOACTIVATE : style & ~WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    /// <summary>Puts the island back on top (other topmost windows can push it down).</summary>
    public static void ReassertTopmost(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
}
