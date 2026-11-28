using System.Windows;
using static Isla.Interop.NativeMethods;

namespace Isla.Interop;

/// <summary>Lists the connected monitors with their pixel bounds and DPI scale.</summary>
public static class MonitorService
{
    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var result = new List<MonitorInfo>();

        // EnumDisplayMonitors calls our callback once per monitor.
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMonitor, ref info))
            {
                var scale = GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 ? dpiX / 96.0 : 1.0;
                var r = info.rcMonitor;
                result.Add(new MonitorInfo(
                    info.szDevice,
                    new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top),
                    (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                    scale));
            }
            return true; // keep enumerating
        }, IntPtr.Zero);

        return result;
    }
}
