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

    // Review fix: valid JSON with nulls must not crash startup.
    [Fact]
    public void Load_replaces_null_lists_with_empty_ones()
    {
        File.WriteAllText(SettingsFile, "{ \"LauncherItems\": null, \"WorldClockTimeZoneIds\": null }");

        var s = new SettingsService(tempDir).Load();

        Assert.Empty(s.LauncherItems);
        Assert.Empty(s.WorldClockTimeZoneIds);
    }

    [Fact]
    public void Load_drops_null_items_and_blank_zone_ids_and_fills_null_strings()
    {
        File.WriteAllText(SettingsFile,
            "{ \"LauncherItems\": [null, { \"Name\": null, \"Target\": null }],"
            + " \"WorldClockTimeZoneIds\": [\"Asia/Tokyo\", null, \" \"] }");

        var s = new SettingsService(tempDir).Load();

        var item = Assert.Single(s.LauncherItems);
        Assert.Equal("", item.Name);
        Assert.Equal("", item.Target);
        Assert.Equal(["Asia/Tokyo"], s.WorldClockTimeZoneIds);
    }

    [Fact]
    public void Load_when_file_locked_returns_defaults_without_overwriting()
    {
        File.WriteAllText(SettingsFile, "{ \"Shape\": \"Floating\" }");
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(IslandShape.Notch, new SettingsService(tempDir).Load().Shape);
        }

        Assert.Contains("Floating", File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void Load_defaults_timer_and_alert_sound()
    {
        var s = new SettingsService(tempDir).Load();

        Assert.Equal(25, s.Timer.WorkMinutes);
        Assert.Equal(5, s.Timer.ShortBreakMinutes);
        Assert.Equal(15, s.Timer.LongBreakMinutes);
        Assert.Equal(4, s.Timer.RoundsBeforeLongBreak);
        Assert.True(s.AlertSound);
    }

    [Fact]
    public void Load_replaces_null_timer_and_clamps_minutes()
    {
        File.WriteAllText(SettingsFile, "{ \"Timer\": null }");
        Assert.Equal(25, new SettingsService(tempDir).Load().Timer.WorkMinutes);

        File.WriteAllText(SettingsFile,
            "{ \"Timer\": { \"WorkMinutes\": 0, \"ShortBreakMinutes\": 999, \"RoundsBeforeLongBreak\": 50 } }");
        var t = new SettingsService(tempDir).Load().Timer;

        Assert.Equal(1, t.WorkMinutes);
        Assert.Equal(180, t.ShortBreakMinutes);
        Assert.Equal(12, t.RoundsBeforeLongBreak);
    }

    [Fact]
    public void Load_defaults_widgets_colours_and_behaviour()
    {
        var s = new SettingsService(tempDir).Load();

        Assert.Equal(WidgetIds.DefaultOrder, s.Widgets.Select(w => w.Id));
        Assert.All(s.Widgets, w => Assert.True(w.Enabled));
        Assert.Equal("#FF0E0E0E", s.BackgroundColor);
        Assert.Null(s.TextColor);
        Assert.True(s.HideInFullScreen);
        Assert.False(s.HoverToShow);
        Assert.Equal(0, s.HideAgainSeconds);
    }

    [Fact]
    public void Load_normalizes_widget_list()
    {
        File.WriteAllText(SettingsFile,
            "{ \"Widgets\": [ {\"Id\":\"timer\",\"Enabled\":false}, {\"Id\":\"bogus\"}, {\"Id\":\"timer\"}, {\"Id\":\"clock\"}, null ] }");

        var w = new SettingsService(tempDir).Load().Widgets;

        Assert.Equal(["timer", "clock", "media", "notes", "clipboard", "volume", "launcher", "inbox", "claude"], w.Select(x => x.Id));
        Assert.False(w[0].Enabled);
        Assert.All(w.Skip(1), x => Assert.True(x.Enabled));
    }

    [Fact]
    public void Load_with_all_widgets_disabled_enables_clock()
    {
        var all = string.Join(",", WidgetIds.DefaultOrder.Select(id => $"{{\"Id\":\"{id}\",\"Enabled\":false}}"));
        File.WriteAllText(SettingsFile, $"{{ \"Widgets\": [ {all} ] }}");

        var w = new SettingsService(tempDir).Load().Widgets;

        Assert.True(w.Single(x => x.Id == WidgetIds.Clock).Enabled);
        Assert.Equal(1, w.Count(x => x.Enabled));
    }

    [Fact]
    public void Load_clamps_hide_again_seconds()
    {
        File.WriteAllText(SettingsFile, "{ \"HideAgainSeconds\": -5 }");
        Assert.Equal(0, new SettingsService(tempDir).Load().HideAgainSeconds);

        File.WriteAllText(SettingsFile, "{ \"HideAgainSeconds\": 500 }");
        Assert.Equal(60, new SettingsService(tempDir).Load().HideAgainSeconds);
    }

    [Fact]
    public void Load_resets_transparent_background()
    {
        File.WriteAllText(SettingsFile, "{ \"BackgroundColor\": \"#00000000\" }");

        Assert.Equal(AppSettings.DefaultBackground, new SettingsService(tempDir).Load().BackgroundColor);
    }

    [Fact]
    public void Load_resets_unparseable_colours()
    {
        File.WriteAllText(SettingsFile, "{ \"BackgroundColor\": \"nope\", \"TextColor\": \"#12\" }");

        var s = new SettingsService(tempDir).Load();

        Assert.Equal("#FF0E0E0E", s.BackgroundColor);
        Assert.Null(s.TextColor);
    }

    [Fact]
    public void Load_accepts_comments_trailing_commas_and_enum_names()
    {
        File.WriteAllText(SettingsFile, "{ // my settings\n \"Shape\": \"Floating\", }");

        Assert.Equal(IslandShape.Floating, new SettingsService(tempDir).Load().Shape);
    }
}
