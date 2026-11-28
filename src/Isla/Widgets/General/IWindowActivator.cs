namespace Isla.Widgets.General;

/// <summary>
/// Restores and brings an existing Win32 window to the foreground.
/// </summary>
public interface IWindowActivator
{
    bool Activate(IntPtr hwnd);
}
