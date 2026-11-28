using System.Windows;

namespace Isla.Interop;

/// <summary>
/// One physical monitor. Windows gives bounds in real pixels; WPF lays out in
/// device-independent pixels (DIPs, 1/96 inch). At 150% scaling, 1 DIP = 1.5 px.
/// </summary>
public sealed record MonitorInfo(string DeviceName, Int32Rect BoundsPx, bool IsPrimary, double DpiScale)
{
    public Rect BoundsDip => new(
        BoundsPx.X / DpiScale,
        BoundsPx.Y / DpiScale,
        BoundsPx.Width / DpiScale,
        BoundsPx.Height / DpiScale);
}
