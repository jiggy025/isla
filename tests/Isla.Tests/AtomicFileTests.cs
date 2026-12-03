using System.Text;

namespace Isla.Tests;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "IslaAtomicFileTests", Guid.NewGuid().ToString("N"));

    public AtomicFileTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Writes_a_new_file_and_replaces_an_existing_one_without_leftovers()
    {
        var path = Path.Combine(dir, "settings.json");

        AtomicFile.WriteAllText(path, "{\"a\":1}");
        Assert.Equal("{\"a\":1}", File.ReadAllText(path));

        AtomicFile.WriteAllText(path, "{\"a\":2}");
        Assert.Equal("{\"a\":2}", File.ReadAllText(path));

        Assert.Equal(["settings.json"], Directory.GetFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public void Writes_utf8_without_a_byte_order_mark()
    {
        var path = Path.Combine(dir, "notes.json");

        AtomicFile.WriteAllText(path, "café");

        var bytes = File.ReadAllBytes(path);
        Assert.Equal(Encoding.UTF8.GetBytes("café"), bytes); // no EF BB BF prefix
    }

    [Fact]
    public void A_symlinked_file_is_written_through_and_stays_a_link()
    {
        var real = Path.Combine(dir, "real.json");
        var link = Path.Combine(dir, "link.json");
        File.WriteAllText(real, "old");
        try
        {
            File.CreateSymbolicLink(link, real);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // creating symlinks needs Developer Mode or admin on Windows: nothing to test here
        }

        AtomicFile.WriteAllText(link, "new");

        Assert.Equal("new", File.ReadAllText(real));
        Assert.NotNull(new FileInfo(link).LinkTarget); // still a link, not replaced by a plain file
    }
}
