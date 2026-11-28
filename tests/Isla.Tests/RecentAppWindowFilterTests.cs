using Isla.Widgets.General;

namespace Isla.Tests;

public sealed class RecentAppWindowFilterTests : IDisposable
{
    private readonly string tempDir =
        Path.Combine(Path.GetTempPath(), "IslaTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false, 0L, 800, 600, 1234u, 9999u, "Chrome_WidgetWin_1", "chrome")]
    [InlineData(true, true, 0L, 800, 600, 1234u, 9999u, "ApplicationFrameWindow", "WindowsTerminal")]
    [InlineData(true, false, 0x00000080L, 800, 600, 1234u, 9999u, "Chrome_WidgetWin_1", "chrome")]
    [InlineData(true, false, 0x00040080L, 800, 600, 1234u, 9999u, "Chrome_WidgetWin_1", "chrome")]
    [InlineData(true, false, 0L, 0, 600, 1234u, 9999u, "Chrome_WidgetWin_1", "chrome")]
    [InlineData(true, false, 0L, 800, 0, 1234u, 9999u, "Chrome_WidgetWin_1", "chrome")]
    [InlineData(true, false, 0L, -10, 600, 1234u, 9999u, "Chrome_WidgetWin_1", "chrome")]
    [InlineData(true, false, 0L, 800, -1, 1234u, 9999u, "Chrome_WidgetWin_1", "chrome")]
    [InlineData(true, false, 0L, 800, 600, 9999u, 9999u, "HwndWrapper", "Isla")]
    [InlineData(true, false, 0L, 800, 600, 0u, 9999u, "HwndWrapper", "Idle")]
    [InlineData(true, false, 0L, 800, 600, 1234u, 9999u, "Chrome_WidgetWin_1", "")]
    [InlineData(true, false, 0L, 800, 600, 1234u, 9999u, "Chrome_WidgetWin_1", "   ")]
    public void Rejects_invisible_cloaked_tool_zero_size_and_self_windows(
        bool visible,
        bool cloaked,
        long exStyle,
        int width,
        int height,
        uint processId,
        uint selfProcessId,
        string className,
        string processName)
    {
        var included = RecentAppWindowFilter.ShouldInclude(
            visible,
            cloaked,
            exStyle,
            width,
            height,
            processId,
            selfProcessId,
            className,
            processName);

        Assert.False(included);
    }

    [Theory]
    [InlineData("Shell_TrayWnd", "explorer")]
    [InlineData("Shell_SecondaryTrayWnd", "explorer")]
    [InlineData("Progman", "explorer")]
    [InlineData("WorkerW", "explorer")]
    [InlineData("ApplicationManager_DesktopShellWindow", "explorer")]
    [InlineData("Windows.UI.Core.CoreWindow", "SearchHost")]
    [InlineData("ApplicationFrameWindow", "ApplicationFrameHost")]
    [InlineData("ApplicationFrameWindow", "ApplicationFrameHost.exe")]
    public void Rejects_windows_shell_classes_and_unwrapped_application_frame_host(
        string className,
        string processName)
    {
        var included = RecentAppWindowFilter.ShouldInclude(
            visible: true,
            cloaked: false,
            exStyle: 0,
            width: 1200,
            height: 800,
            processId: 1234,
            selfProcessId: 9999,
            className: className,
            processName: processName);

        Assert.False(included);
    }

    [Theory]
    [InlineData("Chrome_WidgetWin_1", "Code", 0L)]
    [InlineData("CabinetWClass", "explorer", 0x00040000L)]
    [InlineData("ApplicationFrameWindow", "WindowsTerminal", 0L)]
    [InlineData("CASCADIA_HOSTING_WINDOW_CLASS", "WindowsTerminal", 0L)]
    [InlineData("Notepad", "notepad", 0L)]
    public void Accepts_normal_desktop_app_windows(string className, string processName, long exStyle)
    {
        var included = RecentAppWindowFilter.ShouldInclude(
            visible: true,
            cloaked: false,
            exStyle: exStyle,
            width: 1000,
            height: 700,
            processId: 4321,
            selfProcessId: 9999,
            className: className,
            processName: processName);

        Assert.True(included);
    }

    [Fact]
    public void Win32RecentAppsTracker_initializes_prunes_and_disposes_without_throwing()
    {
        var errorLog = new ErrorLog(tempDir);

        using var tracker = new Win32RecentAppsTracker(errorLog);
        var current = tracker.Current;
        Assert.NotNull(current);

        var distinctKeys = current
            .Select(app => AppTileMatcher.CanonicalKey(app.DisplayName, null, app.ProcessName))
            .Distinct(StringComparer.Ordinal)
            .Count();
        Assert.Equal(current.Count, distinctKeys);

        for (var i = 1; i < current.Count; i++)
        {
            Assert.True(current[i - 1].LastFocusedAt >= current[i].LastFocusedAt);
        }

        tracker.PruneClosedWindows();
        var host = tracker.FindBestClaudeHostWindow("Isla");
        if (host.HasValue)
        {
            Assert.NotEqual(IntPtr.Zero, host.Value);
        }

        tracker.Dispose();

        Assert.False(File.Exists(Path.Combine(tempDir, "error.log")));
    }

    [Fact]
    public void Win32WindowActivator_returns_false_for_zero_or_invalid_handle()
    {
        IWindowActivator activator = new Win32WindowActivator();

        Assert.False(activator.Activate(IntPtr.Zero));
        Assert.False(activator.Activate(new IntPtr(-123456)));
    }
}
