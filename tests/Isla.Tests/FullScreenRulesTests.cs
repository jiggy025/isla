using System.Windows;
using Isla.Interop;

namespace Isla.Tests;

public class FullScreenRulesTests
{
    private static readonly Int32Rect Mon = new(0, 0, 1920, 1080);

    // Values of Windows' QUERY_USER_NOTIFICATION_STATE.
    private const int AcceptsNotifications = 5, Busy = 2, D3DFullScreen = 3, Presentation = 4;

    [Fact]
    public void Window_covering_monitor_is_full_screen() =>
        Assert.True(FullScreenRules.IsFullScreen(new(0, 0, 1920, 1080), Mon, "Chrome_WidgetWin_1", false, false, AcceptsNotifications));

    [Fact]
    public void Desktop_and_shell_windows_are_not_full_screen()
    {
        Assert.False(FullScreenRules.IsFullScreen(new(0, 0, 1920, 1080), Mon, "Progman", false, false, AcceptsNotifications));
        Assert.False(FullScreenRules.IsFullScreen(new(0, 0, 1920, 1080), Mon, "WorkerW", false, false, AcceptsNotifications));
    }

    [Fact]
    public void Maximized_window_with_taskbar_visible_is_not_full_screen() =>
        Assert.False(FullScreenRules.IsFullScreen(new(0, 0, 1920, 1032), Mon, "Notepad", false, false, AcceptsNotifications));

    // Regression: with an auto-hiding taskbar a maximized window covers the whole
    // monitor. It must not count as full-screen, or the island vanishes all day.
    [Fact]
    public void Maximized_window_covering_monitor_with_autohide_taskbar_is_not_full_screen() =>
        Assert.False(FullScreenRules.IsFullScreen(new(-8, -8, 1936, 1096), Mon, "Chrome_WidgetWin_1", false, true, AcceptsNotifications));

    // Regression: apps with custom title bars (Electron, e.g. the Claude app) fake
    // "maximize" by sizing themselves 8 px past the screen edges, without being
    // in the maximized state. Real full-screen windows match the monitor exactly.
    [Fact]
    public void Self_maximized_window_overhanging_edges_is_not_full_screen() =>
        Assert.False(FullScreenRules.IsFullScreen(new(-8, 0, 1936, 1088), Mon, "Chrome_WidgetWin_1", false, false, AcceptsNotifications));

    // Review fix: Windows' "busy" state is system-wide. A video full-screen on the
    // OTHER monitor must not hide the island on this one.
    [Fact]
    public void Busy_state_from_a_window_on_the_other_monitor_does_not_count() =>
        Assert.False(FullScreenRules.IsFullScreen(new(1920, 0, 1920, 1080), Mon, "Chrome_WidgetWin_1", false, false, Busy));

    [Fact]
    public void D3D_full_screen_state_counts_even_if_rect_differs() =>
        Assert.True(FullScreenRules.IsFullScreen(new(0, 0, 800, 600), Mon, "UnityWndClass", false, false, D3DFullScreen));

    [Fact]
    public void Busy_and_presentation_states_count_as_full_screen()
    {
        Assert.True(FullScreenRules.IsFullScreen(new(0, 0, 800, 600), Mon, "X", false, false, Busy));
        Assert.True(FullScreenRules.IsFullScreen(new(0, 0, 800, 600), Mon, "X", false, false, Presentation));
    }

    [Fact]
    public void Own_window_is_never_full_screen() =>
        Assert.False(FullScreenRules.IsFullScreen(new(0, 0, 1920, 1080), Mon, "HwndWrapper", true, false, AcceptsNotifications));

    [Fact]
    public void Full_screen_on_the_other_monitor_does_not_count() =>
        Assert.False(FullScreenRules.IsFullScreen(new(1920, 0, 1920, 1080), Mon, "Chrome_WidgetWin_1", false, false, AcceptsNotifications));
}

