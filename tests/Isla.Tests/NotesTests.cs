using Isla.Widgets.Notes;

namespace Isla.Tests;

public sealed class NotesTests : IDisposable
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

    private sealed class SpyStore(string initial = "") : INotesStore
    {
        public string Saved { get; private set; } = initial;
        public int Saves { get; private set; }
        public string Load() => Saved;

        public void Save(string text)
        {
            Saves++;
            Saved = text;
        }
    }

    private sealed class ThrowingStore : INotesStore
    {
        public string Load() => "";
        public void Save(string text) => throw new IOException("locked");
    }

    [Fact]
    public void FileNotesStore_round_trips_and_missing_file_is_empty()
    {
        var store = new FileNotesStore(tempDir);
        Assert.Equal("", store.Load());

        store.Save("buy milk\nfix bug #3");

        Assert.Equal("buy milk\nfix bug #3", new FileNotesStore(tempDir).Load());
    }

    [Fact]
    public void Typing_marks_dirty_and_SaveIfDirty_saves_once()
    {
        var store = new SpyStore();
        var vm = new NotesWidgetViewModel(store);

        vm.Text = "hello";
        Assert.True(vm.IsDirty);

        vm.SaveIfDirty();
        vm.SaveIfDirty();

        Assert.Equal(1, store.Saves);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public void Flush_saves_pending_text()
    {
        var store = new SpyStore();
        var vm = new NotesWidgetViewModel(store);

        vm.Text = "draft";
        vm.SaveIfDirty(); // what App calls on exit

        Assert.Equal("draft", store.Saved);
    }

    [Fact]
    public void Save_failure_keeps_text_dirty()
    {
        var vm = new NotesWidgetViewModel(new ThrowingStore());

        vm.Text = "important";
        vm.SaveIfDirty();

        Assert.True(vm.IsDirty);
        Assert.Equal("important", vm.Text);
    }

    [Fact]
    public void Loads_existing_text_on_start()
    {
        var vm = new NotesWidgetViewModel(new SpyStore("yesterday's note"));

        Assert.Equal("yesterday's note", vm.Text);
        Assert.False(vm.IsDirty);
    }
}
