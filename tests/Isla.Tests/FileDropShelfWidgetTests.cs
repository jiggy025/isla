using System.ComponentModel;
using Isla.Settings;
using Isla.Widgets.Launcher;
using Isla.Widgets.Shelf;

namespace Isla.Tests;

public sealed class FileDropShelfWidgetTests : IDisposable
{
    private readonly string tempDir =
        Path.Combine(Path.GetTempPath(), "IslaShelfTests", Guid.NewGuid().ToString("N"));

    public FileDropShelfWidgetTests() => Directory.CreateDirectory(tempDir);

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FakeLauncher : IProcessLauncher
    {
        public List<(string Target, string? Args)> Started { get; } = [];
        public bool FailNext { get; set; }

        public void Start(string target, string? arguments)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new Win32Exception("nope");
            }
            Started.Add((target, arguments));
        }
    }

    private sealed class MemoryShelfStore(IEnumerable<string>? initial = null) : IShelfStore
    {
        public List<string> SavedPaths { get; private set; } = initial?.ToList() ?? [];
        public int SaveCount { get; private set; }

        public IReadOnlyList<string> Load() => SavedPaths.ToList();

        public void Save(IReadOnlyList<string> paths)
        {
            SavedPaths = paths.ToList();
            SaveCount++;
        }
    }

    [Fact]
    public void AddPaths_stashes_files_and_folders_dedupes_ignores_urls_and_persists()
    {
        var store = new MemoryShelfStore();
        var launcher = new FakeLauncher();
        var existingFiles = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Docs\report.pdf"] = 2_621_440, // 2.5 MB
            [@"C:\Docs\notes.txt"] = 512,
        };
        var existingDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Work\Assets" };

        var vm = new FileDropShelfWidgetViewModel(
            store,
            launcher,
            path => existingFiles.ContainsKey(path) || existingDirs.Contains(path),
            path => existingDirs.Contains(path),
            path => existingFiles.TryGetValue(path, out var sz) ? sz : null);

        Assert.Equal(WidgetIds.Shelf, vm.Id);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasItems);
        Assert.True(vm.CanAccept([@"C:\Docs\report.pdf"]));
        Assert.False(vm.CanAccept(["https://github.com/jiggy025/isla"]));

        var added = vm.AddPaths([
            @"C:\Docs\report.pdf",
            @"c:\docs\REPORT.PDF", // duplicate
            "https://example.com", // URL rejected
            @"C:\Missing\gone.png", // missing file rejected
            @"C:\Work\Assets",
            @"C:\Docs\notes.txt",
        ]);

        Assert.Equal(3, added);
        Assert.False(vm.IsEmpty);
        Assert.True(vm.HasItems);
        Assert.Equal(3, vm.Items.Count);
        Assert.Equal("report.pdf", vm.Items[0].Name);
        Assert.Equal("2.5 MB", vm.Items[0].Subtitle);
        Assert.Equal("Assets", vm.Items[1].Name);
        Assert.Equal("Folder", vm.Items[1].Subtitle);
        Assert.Equal("notes.txt", vm.Items[2].Name);
        Assert.Equal("512 B", vm.Items[2].Subtitle);
        Assert.Equal(1, store.SaveCount);
        Assert.Equal([@"C:\Docs\report.pdf", @"C:\Work\Assets", @"C:\Docs\notes.txt"], store.SavedPaths);
    }

    [Fact]
    public void Commands_open_reveal_copy_drag_out_remove_and_clear_items()
    {
        var store = new MemoryShelfStore([@"C:\Docs\a.pdf", @"C:\Docs\deleted.pdf", @"C:\Docs\b.png"]);
        var launcher = new FakeLauncher();
        string? copied = null;
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Docs\a.pdf",
            @"C:\Docs\b.png",
        };

        var vm = new FileDropShelfWidgetViewModel(
            store,
            launcher,
            existing.Contains,
            _ => false,
            _ => 1024,
            copyText: text => copied = text);

        // Deleted file pruned on startup.
        Assert.Equal([@"C:\Docs\a.pdf", @"C:\Docs\b.png"], vm.Items.Select(i => i.FilePath));

        vm.OpenCommand.Execute(vm.Items[0]);
        Assert.Equal((@"C:\Docs\a.pdf", (string?)null), launcher.Started[^1]);

        vm.OpenLocationCommand.Execute(vm.Items[0]);
        Assert.Equal(("explorer.exe", "/select,\"C:\\Docs\\a.pdf\""), launcher.Started[^1]);

        vm.CopyPathCommand.Execute(vm.Items[1]);
        Assert.Equal(@"C:\Docs\b.png", copied);

        Assert.Equal([@"C:\Docs\a.pdf"], vm.DragOutPaths(vm.Items[0]));
        Assert.Equal([@"C:\Docs\a.pdf", @"C:\Docs\b.png"], vm.DragOutPaths(null));

        vm.RemoveCommand.Execute(vm.Items[0]);
        Assert.Single(vm.Items);
        Assert.Equal(@"C:\Docs\b.png", vm.Items[0].FilePath);

        vm.ClearCommand.Execute(null);
        Assert.Empty(vm.Items);
        Assert.True(vm.IsEmpty);
        Assert.Empty(store.SavedPaths);
    }

    [Fact]
    public void FileShelfStore_round_trips_and_recovers_from_corrupt_json()
    {
        var store = new FileShelfStore(tempDir);
        Assert.Empty(store.Load());

        store.Save([@"C:\a.txt", @"C:\b.png"]);
        Assert.Equal([@"C:\a.txt", @"C:\b.png"], store.Load());

        File.WriteAllText(Path.Combine(tempDir, "shelf.json"), "{ invalid");
        Assert.Empty(store.Load());
    }
}
