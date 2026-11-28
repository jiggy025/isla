using Isla;

namespace Isla.Tests;

public sealed class ErrorLogTests : IDisposable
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
    public void Append_writes_type_and_message_and_keeps_earlier_entries()
    {
        var log = new ErrorLog(tempDir);

        log.Append(new InvalidOperationException("first boom"));
        log.Append(new ArgumentException("second boom"));

        var text = File.ReadAllText(Path.Combine(tempDir, "error.log"));
        Assert.Contains("InvalidOperationException: first boom", text);
        Assert.Contains("ArgumentException: second boom", text);
    }

    [Fact]
    public void Append_never_throws_even_if_folder_cannot_be_created()
    {
        // A path with an invalid character can't be created; logging must still not throw.
        var log = new ErrorLog(Path.Combine(tempDir, "bad\0name"));

        log.Append(new Exception("ignored"));
    }
}
