using System.Windows;
using Isla.Interop;

namespace Isla.Tests;

public class MonitorPickerTests
{
    // Mirrors this PC: DISPLAY2 is primary, DISPLAY1 sits to its right.
    private static readonly MonitorInfo Primary2 = new(@"\\.\DISPLAY2", new Int32Rect(0, 0, 1920, 1080), true, 1.0);
    private static readonly MonitorInfo Secondary1 = new(@"\\.\DISPLAY1", new Int32Rect(1920, 0, 1920, 1080), false, 1.0);

    [Fact]
    public void Pick_prefers_saved_device_name() =>
        Assert.Equal(@"\\.\DISPLAY1", MonitorPicker.Pick([Primary2, Secondary1], @"\\.\DISPLAY1")!.DeviceName);

    [Fact]
    public void Pick_falls_back_to_primary_when_saved_monitor_missing() =>
        Assert.Equal(@"\\.\DISPLAY2", MonitorPicker.Pick([Primary2, Secondary1], @"\\.\DISPLAY9")!.DeviceName);

    [Fact]
    public void Pick_with_null_preference_returns_primary() =>
        Assert.True(MonitorPicker.Pick([Secondary1, Primary2], null)!.IsPrimary);

    // Review fix: monitors can briefly disappear (DisplayPort sleep, RDP switch).
    [Fact]
    public void Pick_with_no_monitors_returns_null() =>
        Assert.Null(MonitorPicker.Pick([], null));

    [Fact]
    public void Device_name_match_ignores_case() =>
        Assert.Equal(@"\\.\DISPLAY1", MonitorPicker.Pick([Primary2, Secondary1], @"\\.\display1")!.DeviceName);

    [Fact]
    public void BoundsDip_divides_pixels_by_dpi_scale()
    {
        var m = new MonitorInfo(@"\\.\DISPLAY3", new Int32Rect(0, 0, 2880, 1620), true, 1.5);
        Assert.Equal(new Rect(0, 0, 1920, 1080), m.BoundsDip);
    }
}

