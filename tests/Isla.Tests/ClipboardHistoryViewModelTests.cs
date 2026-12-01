using Isla.Widgets.ClockBattery;
using Isla.Widgets.Clipboard;

namespace Isla.Tests;

public class ClipboardHistoryViewModelTests
{
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    // Pretends to be the Windows clipboard. SetText echoes a Copied event, like the real one.
    private sealed class FakeClipboard : IClipboardAccess
    {
        public event EventHandler<ClipContent>? Copied;
        public List<string> Set { get; } = [];
        public void Copy(string text) => Copied?.Invoke(this, new ClipContent(text, null));
        public void CopyImage(byte[] png) => Copied?.Invoke(this, new ClipContent(null, png));

        public void SetText(string text)
        {
            Set.Add(text);
            Copy(text);
        }

        public void SetImage(byte[] png)
        {
            Set.Add("image");
            CopyImage(png);
        }
    }

    private sealed class MemoryPinStore(params ClipContent[] initial) : IPinStore
    {
        public List<ClipContent> Pins { get; private set; } = [.. initial];
        public int Saves { get; private set; }
        public IReadOnlyList<ClipContent> Load() => Pins;

        public void Save(IReadOnlyList<ClipContent> pins)
        {
            Saves++;
            Pins = [.. pins];
        }
    }

    private readonly FakeClock clock = new(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeClipboard clipboard = new();
    private MemoryPinStore pins = new();

    private ClipboardHistoryViewModel Make() => new(clipboard, pins, clock);

    private static IEnumerable<string> Texts(ClipboardHistoryViewModel vm) => vm.Items.Select(i => i.Preview);

    [Fact]
    public void Copied_text_appears_at_top_of_unpinned()
    {
        var vm = Make();

        clipboard.Copy("first");
        clipboard.Copy("second");

        Assert.Equal(["second", "first"], Texts(vm));
        Assert.Equal(clock.Now, vm.Items[0].CopiedAt);
    }

    [Fact]
    public void Same_text_moves_to_top_instead_of_duplicating()
    {
        var vm = Make();
        clipboard.Copy("a");
        clipboard.Copy("b");

        clipboard.Copy("a");

        Assert.Equal(["a", "b"], Texts(vm));
    }

    // Review fix: switching the Clipboard widget off should also stop recording.
    [Fact]
    public void Paused_capture_ignores_copies()
    {
        var vm = Make();

        vm.IsCapturing = false;
        clipboard.Copy("password123");
        vm.IsCapturing = true;
        clipboard.Copy("hello");

        Assert.Equal(["hello"], Texts(vm));
    }

    [Fact]
    public void Whitespace_only_is_ignored()
    {
        var vm = Make();

        clipboard.Copy("   \r\n\t ");

        Assert.Empty(vm.Items);
    }

    [Fact]
    public void Long_text_preview_is_trimmed()
    {
        var vm = Make();

        clipboard.Copy(new string('x', 5000) + "\nmore");

        var preview = vm.Items[0].Preview;
        Assert.True(preview.Length <= 201);
        Assert.EndsWith("…", preview);
        Assert.Equal(5005, vm.Items[0].Content.Text!.Length); // the full text is kept for re-copying
    }

    // Review fix: memory must stay bounded even for heavy copy-pasting.
    [Fact]
    public void Text_over_1_MB_is_not_kept()
    {
        var vm = Make();

        clipboard.Copy(new string('x', ClipboardHistoryViewModel.MaxTextChars + 1));

        Assert.Empty(vm.Items);
    }

    [Fact]
    public void Total_size_budget_evicts_oldest_unpinned()
    {
        var vm = Make();
        var image = new byte[4 * 1024 * 1024]; // 4 MB each

        for (var i = 0; i < 10; i++)
        {
            image[0] = (byte)i; // different images
            clipboard.CopyImage([.. image]);
        }

        var totalBytes = vm.Items.Sum(item => item.Content.ImagePng!.Length);
        Assert.True(totalBytes <= ClipboardHistoryViewModel.MaxTotalBytes, $"{totalBytes} bytes kept");
        Assert.Equal((byte)9, vm.Items[0].Content.ImagePng![0]); // newest kept
    }

    [Fact]
    public void Newlines_become_spaces_in_preview() =>
        Assert.Equal("line one line two", CopyAndGet("line one\r\nline two").Preview);

    private ClipItemViewModel CopyAndGet(string text)
    {
        var vm = Make();
        clipboard.Copy(text);
        return vm.Items[0];
    }

    [Fact]
    public void Keeps_at_most_50_unpinned_items_and_never_drops_pins()
    {
        var vm = Make();
        clipboard.Copy("keep me");
        vm.PinCommand.Execute(vm.Items[0]);

        for (var i = 0; i < 60; i++)
        {
            clipboard.Copy($"item {i}");
        }

        Assert.Equal(51, vm.Items.Count);
        Assert.Equal("keep me", vm.Items[0].Preview); // pins stay first
        Assert.Equal("item 59", vm.Items[1].Preview);
        Assert.DoesNotContain("item 9", Texts(vm));
    }

    [Fact]
    public void Copy_puts_item_back_on_clipboard_and_moves_it_to_top()
    {
        var vm = Make();
        clipboard.Copy("old");
        clipboard.Copy("new");

        vm.CopyCommand.Execute(vm.Items[1]);

        Assert.Equal(["old"], clipboard.Set);
        Assert.Equal(["old", "new"], Texts(vm)); // the echoed Copied event didn't duplicate it
    }

    [Fact]
    public void Images_are_kept_and_deduplicated_by_content()
    {
        var vm = Make();

        clipboard.CopyImage([1, 2, 3]);
        clipboard.CopyImage([1, 2, 3]);

        var item = Assert.Single(vm.Items);
        Assert.True(item.IsImage);
        Assert.Equal("Image", item.Preview);
    }

    [Fact]
    public void Pin_saves_pins_and_pinned_items_load_on_start()
    {
        var vm = Make();
        clipboard.Copy("address");

        vm.PinCommand.Execute(vm.Items[0]);

        Assert.Equal(["address"], pins.Pins.Select(p => p.Text));

        var reopened = new ClipboardHistoryViewModel(new FakeClipboard(), pins, clock);
        var item = Assert.Single(reopened.Items);
        Assert.True(item.IsPinned);
    }

    [Fact]
    public void Unpin_removes_from_saved_pins()
    {
        pins = new MemoryPinStore(new ClipContent("x", null));
        var vm = Make();

        vm.PinCommand.Execute(vm.Items[0]); // toggle off

        Assert.Empty(pins.Pins);
        Assert.False(vm.Items[0].IsPinned);
    }

    [Fact]
    public void Delete_and_Clear_keep_pins()
    {
        var vm = Make();
        clipboard.Copy("pinned");
        vm.PinCommand.Execute(vm.Items[0]);
        clipboard.Copy("a");
        clipboard.Copy("b");

        vm.DeleteCommand.Execute(vm.Items.Single(i => i.Preview == "a"));
        Assert.Equal(["pinned", "b"], Texts(vm));

        vm.ClearCommand.Execute(null);
        Assert.Equal(["pinned"], Texts(vm));
    }

    [Fact]
    public void Deleting_a_pinned_item_unpins_it()
    {
        var vm = Make();
        clipboard.Copy("secret");
        vm.PinCommand.Execute(vm.Items[0]);

        vm.DeleteCommand.Execute(vm.Items[0]);

        Assert.Empty(vm.Items);
        Assert.Empty(pins.Pins);
    }

    [Fact]
    public void Age_labels_move_on_when_refreshed()
    {
        var vm = Make();
        clipboard.Copy("hello");
        Assert.Equal("just now", vm.Items[0].AgeText);

        clock.Now += TimeSpan.FromMinutes(5);
        Assert.Equal("just now", vm.Items[0].AgeText); // nothing changes on its own...

        vm.RefreshAges();
        Assert.Equal("5m ago", vm.Items[0].AgeText); // ...until the refresh tick
    }

    [Fact]
    public void Refreshing_ages_tells_the_screen()
    {
        var vm = Make();
        clipboard.Copy("hello");
        var changed = new List<string?>();
        vm.Items[0].PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        clock.Now += TimeSpan.FromMinutes(2);
        vm.RefreshAges();

        Assert.Contains(nameof(ClipItemViewModel.AgeText), changed);
    }

    [Fact]
    public void Copying_again_resets_the_age()
    {
        var vm = Make();
        clipboard.Copy("hello");
        clock.Now += TimeSpan.FromHours(2);
        vm.RefreshAges();
        Assert.Equal("2h ago", vm.Items[0].AgeText);

        clipboard.Copy("hello");

        Assert.Equal("just now", vm.Items[0].AgeText);
    }
}
