using Isla.Settings;
using Microsoft.Win32;

namespace Isla.Tests;

// Uses a throwaway key under HKCU\Software\IslaTests, never the real Run key.
public sealed class StartupRegistrationTests : IDisposable
{
    private readonly string testRoot = $@"Software\IslaTests\{Guid.NewGuid():N}";
    private string RunPath => testRoot + @"\Run";
    private const string Exe = @"C:\Apps\Isla\Isla.exe";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false);

    private RegistryStartupRegistration Make(string exe = Exe) => new(Registry.CurrentUser, RunPath, exe);

    private object? RawValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunPath);
        return key?.GetValue("Isla");
    }

    [Fact]
    public void IsEnabled_false_when_missing() => Assert.False(Make().IsEnabled);

    [Fact]
    public void Enable_writes_quoted_current_path()
    {
        var reg = Make();

        reg.SetEnabled(true);

        Assert.Equal("\"C:\\Apps\\Isla\\Isla.exe\"", RawValue());
        Assert.True(reg.IsEnabled);
    }

    [Fact]
    public void Disable_removes_value()
    {
        var reg = Make();
        reg.SetEnabled(true);

        reg.SetEnabled(false);

        Assert.Null(RawValue());
        Assert.False(reg.IsEnabled);
    }

    [Fact]
    public void IsEnabled_false_when_path_points_elsewhere()
    {
        Make(@"D:\Old\Isla.exe").SetEnabled(true); // Isla was moved since

        Assert.False(Make().IsEnabled);
    }

    [Fact]
    public void Path_comparison_ignores_case_and_quotes()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunPath))
        {
            key.SetValue("Isla", @"c:\apps\isla\ISLA.EXE");
        }

        Assert.True(Make().IsEnabled);
    }
}
