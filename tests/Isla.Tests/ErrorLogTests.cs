namespace Isla.Tests;

public sealed class ErrorLogTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "IslaErrorLogTests", Guid.NewGuid().ToString("N"));

    public ErrorLogTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private string LogPath => Path.Combine(dir, "error.log");
    private string OldPath => Path.Combine(dir, "error.old.log");

    [Fact]
    public void Append_writes_type_and_message_and_keeps_earlier_entries()
    {
        var log = new ErrorLog(dir);

        log.Append(new InvalidOperationException("first boom"));
        log.Append(new ArgumentException("second boom"));

        var text = File.ReadAllText(LogPath);
        Assert.Contains("InvalidOperationException: first boom", text);
        Assert.Contains("ArgumentException: second boom", text);
    }

    [Fact]
    public void Append_never_throws_even_if_folder_cannot_be_created()
    {
        // A path with an invalid character can't be created; logging must still not throw.
        var log = new ErrorLog(Path.Combine(dir, "bad\0name"));

        log.Append(new Exception("ignored"));
    }

    [Fact]
    public void A_full_log_rolls_over_to_error_old_log()
    {
        File.WriteAllText(LogPath, new string('x', (int)ErrorLog.MaxBytes + 10));

        new ErrorLog(dir).Append(new InvalidOperationException("fresh entry"));

        Assert.True(File.Exists(OldPath));
        Assert.StartsWith("xxxx", File.ReadAllText(OldPath));
        var current = File.ReadAllText(LogPath);
        Assert.Contains("fresh entry", current);
        Assert.True(current.Length < 10_000);
    }

    [Fact]
    public void Entries_logged_from_many_threads_at_once_are_all_kept()
    {
        var log = new ErrorLog(dir);

        Parallel.For(0, 50, i => log.Append(new InvalidOperationException($"entry-{i}-end")));

        var text = File.ReadAllText(LogPath);
        for (var i = 0; i < 50; i++)
        {
            Assert.Contains($"entry-{i}-end", text);
        }
    }
}
