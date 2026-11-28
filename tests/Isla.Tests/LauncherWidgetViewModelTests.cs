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

    // ---- Easy launcher editing (spec 5.6) ----

    // Fake file system: these paths "exist"; folders are listed separately.
    private static readonly HashSet<string> Existing = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Users\J\Desktop\Visual Studio Code.lnk",
        @"C:\Windows\notepad.exe",
        @"C:\Users\J\Downloads",
        @"D:\Projects\My.App",
    };

    private static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Users\J\Downloads",
        @"D:\Projects\My.App",
    };

    private static LauncherWidgetViewModel Editable(SpyLauncher? spy = null, params LauncherItem[] items) =>
        new(items, spy ?? new SpyLauncher(), Existing.Contains, Folders.Contains);

    [Fact]
    public void AddPaths_names_files_without_extension()
    {
        var vm = Editable();

        vm.AddPaths([@"C:\Users\J\Desktop\Visual Studio Code.lnk", @"C:\Windows\notepad.exe"]);

        Assert.Equal(["Visual Studio Code", "notepad"], vm.Entries.Select(e => e.Name));
        Assert.Equal(@"C:\Users\J\Desktop\Visual Studio Code.lnk", vm.Entries[0].Target);
    }

    [Fact]
    public void AddPaths_names_folders_by_full_folder_name()
    {
        var vm = Editable();

        vm.AddPaths([@"C:\Users\J\Downloads", @"D:\Projects\My.App"]);

        Assert.Equal(["Downloads", "My.App"], vm.Entries.Select(e => e.Name));
    }

    [Fact]
    public void AddPaths_names_links_by_host_without_www()
    {
        var vm = Editable();

        vm.AddPaths(["https://www.youtube.com/watch?v=abc"]);

        var e = Assert.Single(vm.Entries);
        Assert.Equal("youtube.com", e.Name);
        Assert.True(e.IsAvailable);
    }

    [Fact]
    public void AddPaths_skips_duplicates_and_missing_paths_and_returns_count()
    {
        var vm = Editable(null, Item("Notepad", @"C:\Windows\notepad.exe"));

        var added = vm.AddPaths([@"c:\windows\NOTEPAD.EXE", @"C:\nope\gone.exe", @"C:\Users\J\Downloads"]);

        Assert.Equal(1, added);
        Assert.Equal(["Notepad", "Downloads"], vm.Entries.Select(e => e.Name));
    }

    [Fact]
    public void AddPaths_raises_ItemsChanged_once_and_Items_reflects_entries()
    {
        var vm = Editable();
        var raised = 0;
        vm.ItemsChanged += (_, _) => raised++;

        vm.AddPaths([@"C:\Windows\notepad.exe", @"C:\Users\J\Downloads"]);

        Assert.Equal(1, raised);
        Assert.Equal([@"C:\Windows\notepad.exe", @"C:\Users\J\Downloads"], vm.Items.Select(i => i.Target));
    }

    [Fact]
    public void AddPaths_with_nothing_new_raises_nothing()
    {
        var vm = Editable();
        var raised = 0;
        vm.ItemsChanged += (_, _) => raised++;

        vm.AddPaths([@"C:\nope\gone.exe"]);

        Assert.Equal(0, raised);
    }

    [Fact]
    public void Added_entries_get_their_icon()
    {
        var icon = new System.Windows.Media.DrawingImage();
        var vm = new LauncherWidgetViewModel([], new SpyLauncher(), Existing.Contains, Folders.Contains, _ => icon);

        vm.AddPaths([@"C:\Windows\notepad.exe"]);

        Assert.Same(icon, vm.Entries[0].Icon);
    }

    [Fact]
    public void Remove_deletes_the_entry_and_raises_ItemsChanged()
    {
        var vm = Editable(null, Item("Notepad", @"C:\Windows\notepad.exe"), Item("DL", @"C:\Users\J\Downloads"));
        var raised = 0;
        vm.ItemsChanged += (_, _) => raised++;

        vm.RemoveCommand.Execute(vm.Entries[0]);

        Assert.Equal(["DL"], vm.Entries.Select(e => e.Name));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void OpenLocation_selects_the_file_in_explorer()
    {
        var spy = new SpyLauncher();
        var vm = Editable(spy, Item("Notepad", @"C:\Windows\notepad.exe"));

        vm.OpenLocationCommand.Execute(vm.Entries[0]);

        Assert.Equal(("explorer.exe", (string?)"/select,\"C:\\Windows\\notepad.exe\""), spy.Started.Single());
    }

    [Fact]
    public void OpenLocation_is_disabled_for_links()
    {
        var vm = Editable(null, Item("YT", "https://youtube.com"));

        Assert.False(vm.OpenLocationCommand.CanExecute(vm.Entries[0]));
    }

    [Fact]
    public void Launcher_never_takes_the_collapsed_pill()
    {
        var vm = new LauncherWidgetViewModel([], new SpyLauncher(), _ => true);

        Assert.False(vm.IsActive);
        Assert.Equal(Isla.Widgets.WidgetPriority.Never, vm.Priority);
    }
}
