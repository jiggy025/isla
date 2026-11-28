using System.Text;
using Isla.Widgets.Clipboard;

namespace Isla.Tests;

public sealed class EncryptedPinStoreTests : IDisposable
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

    [Fact]
    public void Round_trips_text_and_image_and_file_is_not_plain_text()
    {
        var store = new EncryptedPinStore(tempDir);

        store.Save([new ClipContent("my home address", null), new ClipContent(null, [9, 8, 7])]);
        var loaded = new EncryptedPinStore(tempDir).Load();

        Assert.Equal("my home address", loaded[0].Text);
        Assert.Equal(new byte[] { 9, 8, 7 }, loaded[1].ImagePng);

        var raw = File.ReadAllBytes(Path.Combine(tempDir, "pins.dat"));
        Assert.DoesNotContain("home address", Encoding.UTF8.GetString(raw));
    }

    // Review fix: an unreadable pins.dat is kept aside, not silently overwritten.
    [Fact]
    public void Corrupt_file_is_kept_as_bad_before_overwrite()
    {
        Directory.CreateDirectory(tempDir);
        File.WriteAllBytes(Path.Combine(tempDir, "pins.dat"), [1, 2, 3, 4]);
        var store = new EncryptedPinStore(tempDir);

        Assert.Empty(store.Load());
        store.Save([new ClipContent("new pin", null)]);

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(tempDir, "pins.dat.bad")));
        Assert.Equal("new pin", new EncryptedPinStore(tempDir).Load().Single().Text);
    }

    [Fact]
    public void Missing_or_corrupt_file_loads_empty()
    {
        Assert.Empty(new EncryptedPinStore(tempDir).Load());

        Directory.CreateDirectory(tempDir);
        File.WriteAllBytes(Path.Combine(tempDir, "pins.dat"), [1, 2, 3, 4]);

        Assert.Empty(new EncryptedPinStore(tempDir).Load());
    }
}
