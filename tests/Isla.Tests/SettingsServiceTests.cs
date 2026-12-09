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

    // ---- AI Sessions page merged into General: alerts setting + migration ----

    [Fact]
    public void New_settings_have_ai_session_alerts_on_and_no_claude_page()
    {
        var s = new SettingsService(tempDir).Load();

        Assert.True(s.AiSessionAlerts);
        Assert.DoesNotContain(s.Widgets, w => w.Id == WidgetIds.Claude);
    }

    [Fact]
    public void Old_disabled_claude_page_migrates_to_alerts_off()
    {
        File.WriteAllText(SettingsFile, "{ \"Widgets\": [ {\"Id\":\"claude\",\"Enabled\":false} ] }");

        var s = new SettingsService(tempDir).Load();

        Assert.False(s.AiSessionAlerts);
        Assert.DoesNotContain(s.Widgets, w => w.Id == WidgetIds.Claude);
    }

    [Fact]
    public void Old_enabled_claude_page_migrates_to_alerts_on()
    {
        File.WriteAllText(SettingsFile, "{ \"Widgets\": [ {\"Id\":\"claude\",\"Enabled\":true} ] }");

        Assert.True(new SettingsService(tempDir).Load().AiSessionAlerts);
    }

    [Fact]
    public void Explicit_alerts_value_wins_over_old_page_entry()
    {
        File.WriteAllText(SettingsFile,
            "{ \"AiSessionAlerts\": false, \"Widgets\": [ {\"Id\":\"claude\",\"Enabled\":true} ] }");

        Assert.False(new SettingsService(tempDir).Load().AiSessionAlerts);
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

        Assert.Equal(["timer", "clock", "media", "notes", "clipboard", "volume", "shelf", "launcher", "inbox", "ai-limits"], w.Select(x => x.Id));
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

    [Fact]
    public void Load_defaults_general_apps_to_empty_and_round_trips()
    {
        var svc = new SettingsService(tempDir);
        Assert.Empty(svc.Load().GeneralApps);

        var settings = new AppSettings
        {
            GeneralApps =
            [
                new WatchedAppSetting
                {
                    Key = "antigravity",
                    DisplayName = "Antigravity",
                    AppUserModelId = "electron.app.Antigravity",
                    ExecutablePath = @"C:\Apps\Antigravity.exe",
                    IconPath = @"C:\Icons\ag.png",
                },
                new WatchedAppSetting
                {
                    Key = "edge",
                    DisplayName = "Edge",
                    AppUserModelId = "MSEdge",
                },
            ],
        };
        svc.Save(settings);

        var loaded = svc.Load();

        Assert.Equal(2, loaded.GeneralApps.Count);
        Assert.Equal("antigravity", loaded.GeneralApps[0].Key);
        Assert.Equal("Antigravity", loaded.GeneralApps[0].DisplayName);
        Assert.Equal("electron.app.Antigravity", loaded.GeneralApps[0].AppUserModelId);
        Assert.Equal(@"C:\Apps\Antigravity.exe", loaded.GeneralApps[0].ExecutablePath);
        Assert.Equal(@"C:\Icons\ag.png", loaded.GeneralApps[0].IconPath);
        Assert.Equal("edge", loaded.GeneralApps[1].Key);
        Assert.Null(loaded.GeneralApps[1].ExecutablePath);
    }

    [Fact]
    public void Load_normalizes_general_apps_deduping_dropping_blanks_and_capping_at_six()
    {
        File.WriteAllText(SettingsFile,
            """
            {
              "GeneralApps": [
                null,
                { "Key": "  ", "DisplayName": "  " },
                { "Key": "Edge", "DisplayName": "Microsoft Edge", "AppUserModelId": "MSEdge" },
                { "Key": "edge", "DisplayName": "Duplicate Edge" },
                { "Key": "claude", "DisplayName": "Claude" },
                { "Key": "antigravity", "DisplayName": "Antigravity" },
                { "Key": "codex", "DisplayName": "Codex" },
                { "Key": "discord", "DisplayName": "Discord" },
                { "Key": "spotify", "DisplayName": "Spotify" },
                { "Key": "thunderbird", "DisplayName": "Thunderbird" }
              ]
            }
            """);

        var apps = new SettingsService(tempDir).Load().GeneralApps;

        Assert.Equal(6, apps.Count);
        Assert.Equal(["edge", "claude", "antigravity", "codex", "discord", "spotify"], apps.Select(a => a.Key));
        Assert.Equal("Microsoft Edge", apps[0].DisplayName);
    }

    [Fact]
    public void Load_replaces_null_general_apps_with_empty_list()
    {
        File.WriteAllText(SettingsFile, "{ \"GeneralApps\": null }");

        Assert.Empty(new SettingsService(tempDir).Load().GeneralApps);
    }

    [Fact]
    public void Load_round_trips_and_normalizes_floating_position()
    {
        var svc = new SettingsService(tempDir);
        svc.Save(new AppSettings
        {
            Shape = IslandShape.Floating,
            FloatingCenterXDip = 640.5,
            FloatingTopDip = 120.25,
        });

        var loaded = svc.Load();
        Assert.Equal(640.5, loaded.FloatingCenterXDip);
        Assert.Equal(120.25, loaded.FloatingTopDip);

        File.WriteAllText(SettingsFile, "{ \"FloatingCenterXDip\": -10, \"FloatingTopDip\": 50 }");
        var neg = svc.Load();
        Assert.Null(neg.FloatingCenterXDip);
        Assert.Null(neg.FloatingTopDip);

        File.WriteAllText(SettingsFile, "{ \"FloatingCenterXDip\": 300 }");
        var partial = svc.Load();
        Assert.Null(partial.FloatingCenterXDip);
        Assert.Null(partial.FloatingTopDip);
    }

    [Fact]
    public void Load_round_trips_ai_limits_settings_and_ignores_legacy_keys()
    {
        var svc = new SettingsService(tempDir);
        svc.Save(new AppSettings
        {
            AiLimits = new AiLimitsSettings
            {
                LimitPeeksEnabled = false,
                ShowRemainingPercent = false,
            },
        });

        var loaded = svc.Load().AiLimits;
        Assert.False(loaded.LimitPeeksEnabled);
        Assert.False(loaded.ShowRemainingPercent);

        File.WriteAllText(SettingsFile, "{ \"AiLimits\": { \"ClaudeDailyTokens\": 5000000, \"AntigravityDailyTurns\": 50 } }");
        var upgraded = svc.Load().AiLimits;
        Assert.True(upgraded.LimitPeeksEnabled);
        Assert.True(upgraded.ShowRemainingPercent);
        Assert.False(upgraded.BackgroundProbeEnabled);
    }

    [Fact]
    public void Load_sets_onboarding_false_on_fresh_install_and_true_for_upgraded_files()
    {
        // Brand-new user (missing file) sees first-run onboarding.
        var fresh = new SettingsService(tempDir).Load();
        Assert.False(fresh.OnboardingCompleted);

        // Existing pre-onboarding settings.json without the key upgrades seamlessly without nagging.
        File.WriteAllText(SettingsFile, "{ \"Shape\": \"Floating\" }");
        var upgraded = new SettingsService(tempDir).Load();
        Assert.True(upgraded.OnboardingCompleted);

        // Explicit onboarding false and opt-in BackgroundProbeEnabled true in JSON are preserved.
        File.WriteAllText(SettingsFile, "{ \"OnboardingCompleted\": false, \"AiLimits\": { \"BackgroundProbeEnabled\": true } }");
        var explicitFlags = new SettingsService(tempDir).Load();
        Assert.False(explicitFlags.OnboardingCompleted);
        Assert.True(explicitFlags.AiLimits.BackgroundProbeEnabled);
    }

    [Fact]
    public void Module_widget_named_like_ai_sessions_is_not_registered()
    {
        var widgets = new SettingsService(tempDir).Load([new ModuleWidgetDescriptor(WidgetIds.Claude, DefaultEnabled: true)]).Widgets;

        Assert.DoesNotContain(widgets, w => w.Id == WidgetIds.Claude);
    }

    [Fact]
    public void Load_preserves_and_appends_registered_module_widgets_while_still_dropping_unknown_ids()
    {
        File.WriteAllText(
            SettingsFile,
            "{ \"Widgets\": [ {\"Id\":\"pro.shelf\",\"Enabled\":false}, {\"Id\":\"bogus\"}, {\"Id\":\"clock\",\"Enabled\":true} ] }");

        var moduleDefs = new[]
        {
            new ModuleWidgetDescriptor("pro.shelf", DefaultEnabled: true),
            new ModuleWidgetDescriptor("pro.profiles", DefaultEnabled: false),
        };

        var widgets = new SettingsService(tempDir).Load(moduleDefs).Widgets;

        Assert.DoesNotContain(widgets, w => w.Id == "bogus");
        Assert.Equal("pro.shelf", widgets[0].Id);
        Assert.False(widgets[0].Enabled); // saved user toggle preserved
        Assert.Equal("clock", widgets[1].Id);
        var profiles = Assert.Single(widgets, w => w.Id == "pro.profiles");
        Assert.False(profiles.Enabled); // new module default enabled respected
    }

    [Fact]
    public void Load_defaults_approve_from_island_to_true_and_normalizes_null()
    {
        Assert.True(new SettingsService(tempDir).Load().ApproveFromIsland);

        File.WriteAllText(SettingsFile, "{ \"Shape\": \"Floating\" }");
        Assert.True(new SettingsService(tempDir).Load().ApproveFromIsland);

        File.WriteAllText(SettingsFile, "{ \"ApproveFromIsland\": null }");
        Assert.True(new SettingsService(tempDir).Load().ApproveFromIsland);

        File.WriteAllText(SettingsFile, "{ \"ApproveFromIsland\": false }");
        Assert.False(new SettingsService(tempDir).Load().ApproveFromIsland);
    }
}
