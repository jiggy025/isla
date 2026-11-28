using Isla.Interop;

namespace Isla.Widgets.General;

/// <summary>
/// Win32 implementation of <see cref="IWindowActivator"/> that restores minimized windows and focuses them.
/// </summary>
public sealed class Win32WindowActivator : IWindowActivator
{
    public bool Activate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        if (NativeMethods.IsIconic(hwnd))
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        }

        return NativeMethods.SetForegroundWindow(hwnd);
    }
}
