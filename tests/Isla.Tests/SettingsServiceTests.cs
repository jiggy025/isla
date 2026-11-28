using Isla.Island;
using Isla.Settings;

namespace Isla.Tests;

// IDisposable: xUnit creates a new instance per test and calls Dispose after it,
// so every test gets its own empty temp folder.
public sealed class SettingsServiceTests : IDisposable
{
    private readonly string tempDir =
        Path.Combine(Path.GetTempPath(), "IslaTests", Guid.NewGuid().ToString("N"));

    public SettingsServiceTests() => Directory.CreateDirectory(tempDir);

    public void Dispose() => Directory.Delete(tempDir, recursive: true);

    private string SettingsFile => Path.Combine(tempDir, "settings.json");

    [Fact]
    public void Load_when_file_missing_returns_defaults_and_creates_file()
    {
        var s = new SettingsService(tempDir).Load();

        Assert.Equal(IslandShape.Notch, s.Shape);
        Assert.Empty(s.LauncherItems);
        Assert.True(File.Exists(SettingsFile));
    }

    [Fact]
    public void Save_then_Load_round_trips()
    {
        var svc = new SettingsService(tempDir);
        svc.Save(new AppSettings
        {
            Shape = IslandShape.Floating,
            LauncherItems = [new LauncherItem { Name = "Notepad", Target = @"C:\Windows\notepad.exe" }],
        });

        var s = svc.Load();

        Assert.Equal(IslandShape.Floating, s.Shape);
        Assert.Equal("Notepad", s.LauncherItems.Single().Name);
    }

    [Fact]
    public void Load_when_file_corrupt_returns_defaults_and_keeps_backup()
    {
        File.WriteAllText(SettingsFile, "{ not json");

        var s = new SettingsService(tempDir).Load();

        Assert.Equal(IslandShape.Notch, s.Shape);
        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(tempDir, "settings.json.bak")));
    }

    [Fact]
    public void Load_accepts_comments_trailing_commas_and_enum_names()
    {
        File.WriteAllText(SettingsFile, "{ // my settings\n \"Shape\": \"Floating\", }");

        Assert.Equal(IslandShape.Floating, new SettingsService(tempDir).Load().Shape);
    }
}
