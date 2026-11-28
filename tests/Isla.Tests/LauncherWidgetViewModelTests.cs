using System.ComponentModel;
using Isla.Settings;
using Isla.Widgets.Launcher;

namespace Isla.Tests;

public class LauncherWidgetViewModelTests
{
    // A "spy" records what it was asked to do instead of really starting programs.
    private sealed class SpyLauncher : IProcessLauncher
    {
        public List<(string Target, string? Args)> Started { get; } = [];
        public void Start(string target, string? arguments) => Started.Add((target, arguments));
    }

    private sealed class ThrowingLauncher : IProcessLauncher
    {
        public void Start(string target, string? arguments) => throw new Win32Exception(2, "File not found");
    }

    private static LauncherItem Item(string name, string target, string? args = null) =>
        new() { Name = name, Target = target, Arguments = args };

    [Fact]
    public void Missing_target_is_unavailable_and_launch_is_noop()
    {
        var spy = new SpyLauncher();
        var vm = new LauncherWidgetViewModel([Item("Gone", @"C:\nope.exe")], spy, _ => false);

        vm.LaunchCommand.Execute(vm.Entries[0]);

        Assert.False(vm.Entries[0].IsAvailable);
        Assert.Empty(spy.Started);
    }

    [Fact]
    public void Available_target_launches_with_arguments()
    {
        var spy = new SpyLauncher();
        var vm = new LauncherWidgetViewModel([Item("Code", @"C:\code.exe", "--new-window")], spy, _ => true);

        vm.LaunchCommand.Execute(vm.Entries[0]);

        Assert.Equal((@"C:\code.exe", (string?)"--new-window"), spy.Started.Single());
    }

    [Fact]
    public void Urls_are_always_available()
    {
        var vm = new LauncherWidgetViewModel([Item("Gmail", "https://mail.google.com")], new SpyLauncher(), _ => false);

        Assert.True(vm.Entries[0].IsAvailable);
    }

    [Fact]
    public void Launch_failure_sets_status_text_instead_of_throwing()
    {
        var vm = new LauncherWidgetViewModel([Item("Bad", @"C:\bad.exe")], new ThrowingLauncher(), _ => true);

        vm.LaunchCommand.Execute(vm.Entries[0]);

        Assert.Equal("Couldn't open Bad", vm.StatusText);
    }

    [Fact]
    public void Launcher_never_takes_the_collapsed_pill()
    {
        var vm = new LauncherWidgetViewModel([], new SpyLauncher(), _ => true);

        Assert.False(vm.IsActive);
        Assert.Equal(Isla.Widgets.WidgetPriority.Never, vm.Priority);
    }
}
