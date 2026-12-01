using System.ComponentModel;
using System.Windows;
using Isla.Modules;
using Isla.Settings;
using Isla.Widgets;
using Isla.Widgets.ClockBattery;

namespace Isla.Tests;

public sealed class ModuleLoaderTests : IDisposable
{
    private readonly string tempDir =
        Path.Combine(Path.GetTempPath(), "IslaModuleTests", Guid.NewGuid().ToString("N"));

    public ModuleLoaderTests() => Directory.CreateDirectory(tempDir);

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FakeClock : IClock
    {
        public DateTimeOffset Now => new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeWidget(string id, string title) : IWidget
    {
        public string Id => id;
        public string Title => title;
        public int Priority => WidgetPriority.Never;
        public bool IsActive => false;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }

    private sealed class GoodModule(string moduleId, params IslaModuleWidget[] widgets) : IIslaModule
    {
        public bool Disposed { get; private set; }
        public string ModuleId => moduleId;
        public string DisplayName => $"Module {moduleId}";
        public string Version => "1.0.0";
        public IReadOnlyList<IslaModuleWidget> CreateWidgets(IslaModuleContext context) => widgets;
        public ResourceDictionary? CreateTemplates() => null;
        public void Dispose() => Disposed = true;
    }

    private sealed class ThrowingModule : IIslaModule
    {
        public string ModuleId => "bad.module";
        public string DisplayName => "Broken";
        public string Version => "0.1.0";
        public IReadOnlyList<IslaModuleWidget> CreateWidgets(IslaModuleContext context) =>
            throw new InvalidOperationException("boom");
        public ResourceDictionary? CreateTemplates() => null;
        public void Dispose() { }
    }

    private sealed class LicensedProModule : IIslaModule, ILicenseStatusProvider
    {
        public string ModuleId => "isla.pro";
        public string DisplayName => "Isla Pro";
        public string Version => "1.0.0";
        public string PlanDisplayName => "Pro Lifetime";
        public bool IsLicensed => true;
        public string StatusSummary => "Active";
        public IReadOnlyList<IslaModuleWidget> CreateWidgets(IslaModuleContext context) =>
            [new IslaModuleWidget(new FakeWidget("pro.shelf", "Shelf"), "File Drop Shelf", DefaultEnabled: true)];
        public ResourceDictionary? CreateTemplates() => null;
        public void Dispose() { }
    }

    private IslaModuleContext MakeContext() => new(
        tempDir,
        () => new AppSettings(),
        new FakeClock(),
        new ErrorLog(tempDir),
        () => true,
        () => { });

    [Fact]
    public void LoadFromInstances_registers_unique_widgets_isolates_throwing_modules_and_exposes_license_provider()
    {
        var good = new GoodModule(
            "community.sample",
            new IslaModuleWidget(new FakeWidget("community.weather", "Weather"), "Weather"),
            new IslaModuleWidget(new FakeWidget(WidgetIds.Clock, "Shadow Clock"), "Shadow Clock")); // collides with built-in -> skipped
        var broken = new ThrowingModule();
        var pro = new LicensedProModule();

        using var host = ModuleLoader.LoadFromInstances([good, broken, pro], MakeContext());

        Assert.Equal(2, host.Modules.Count);
        Assert.Equal(["community.weather", "pro.shelf"], host.AllWidgets.Select(w => w.Id));
        Assert.Equal("Weather", host.WidgetDisplayNames["community.weather"]);
        Assert.Equal("File Drop Shelf", host.WidgetDisplayNames["pro.shelf"]);
        Assert.NotNull(host.LicenseProvider);
        Assert.Equal("Pro Lifetime", host.LicenseProvider.PlanDisplayName);
        Assert.True(host.LicenseProvider.IsLicensed);
    }

    [Fact]
    public void Module_cannot_take_the_ai_sessions_widget_id()
    {
        var mod = new GoodModule(
            "community.sneaky",
            new IslaModuleWidget(new FakeWidget(WidgetIds.Claude, "Fake AI"), "Fake AI"),
            new IslaModuleWidget(new FakeWidget("community.ok", "Ok"), "Ok"));

        using var host = ModuleLoader.LoadFromInstances([mod], MakeContext());

        Assert.Equal(["community.ok"], host.AllWidgets.Select(w => w.Id));
    }

    [Fact]
    public void LoadFromDirectory_handles_missing_empty_and_corrupt_dlls_safely()
    {
        var missingDir = Path.Combine(tempDir, "does-not-exist");
        using var emptyHost = ModuleLoader.LoadFromDirectory(missingDir, MakeContext());
        Assert.Empty(emptyHost.Modules);
        Assert.Empty(emptyHost.AllWidgets);

        var modDir = Path.Combine(tempDir, "modules");
        Directory.CreateDirectory(modDir);
        File.WriteAllText(Path.Combine(modDir, "corrupt.dll"), "not a valid PE assembly");

        using var corruptHost = ModuleLoader.LoadFromDirectory(modDir, MakeContext());
        Assert.Empty(corruptHost.Modules);
        Assert.Empty(corruptHost.AllWidgets);
    }

    [Fact]
    public void Dispose_disposes_all_loaded_modules()
    {
        var mod = new GoodModule("community.one", new IslaModuleWidget(new FakeWidget("community.one", "One"), "One"));
        var host = ModuleLoader.LoadFromInstances([mod], MakeContext());

        Assert.False(mod.Disposed);
        host.Dispose();
        Assert.True(mod.Disposed);
    }
}
