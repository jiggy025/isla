using System.Windows;
using Isla.Interop;
using Isla.Island;
using Isla.Settings;
using Isla.Updates;
using Isla.Widgets.AiLimits;

namespace Isla.Tests;

public class SettingsViewModelTests
{
    private sealed class FakeStartup : IStartupRegistration
    {
        public bool IsEnabled { get; private set; }
        public void SetEnabled(bool enabled) => IsEnabled = enabled;
    }

    private static readonly MonitorInfo Display2 = new(@"\\.\DISPLAY2", new Int32Rect(0, 0, 1920, 1080), true, 1.0);
    private static readonly MonitorInfo Display1 = new(@"\\.\DISPLAY1", new Int32Rect(1920, 0, 2560, 1440), false, 1.0);

    private readonly AppSettings settings = new();
    private readonly FakeStartup startup = new();
    private int applies;

    private SettingsViewModel Make() => new(settings, startup, [Display2, Display1], _ => applies++);

    [Fact]
    public void Changing_shape_updates_settings_and_applies()
    {
        var vm = Make();

        vm.Shape = IslandShape.Floating;

        Assert.Equal(IslandShape.Floating, settings.Shape);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Preset_sets_both_colours_and_applies_once()
    {
        var vm = Make();
        var light = ThemeColors.Presets.Single(p => p.Name == "Light");

        vm.UsePresetCommand.Execute(light);

        Assert.Equal("#FFF2F2F2", settings.BackgroundColor);
        Assert.Equal("#FF111111", settings.TextColor);
        Assert.Equal("#FFF2F2F2", vm.BackgroundHex);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Invalid_background_keeps_previous_and_sets_error()
    {
        var vm = Make();

        vm.BackgroundHex = "#12";

        Assert.Equal(AppSettings.DefaultBackground, settings.BackgroundColor);
        Assert.NotNull(vm.ColorError);
        Assert.Equal(0, applies);

        vm.BackgroundHex = "#1E3A2F";

        Assert.Equal("#1E3A2F", settings.BackgroundColor);
        Assert.Null(vm.ColorError);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Duplicate_leading_hash_is_collapsed_in_hex_colour_boxes()
    {
        var vm = Make();

        vm.BackgroundHex = "##12";
        Assert.Equal("#12", vm.BackgroundHex);
        Assert.NotNull(vm.ColorError);
        Assert.Equal(0, applies);

        vm.BackgroundHex = "##1E3A2F";
        Assert.Equal("#1E3A2F", vm.BackgroundHex);
        Assert.Equal("#1E3A2F", settings.BackgroundColor);
        Assert.Null(vm.ColorError);
        Assert.Equal(1, applies);

        vm.TextHex = "###FFFFFF";
        Assert.Equal("#FFFFFF", vm.TextHex);
        Assert.Equal("#FFFFFF", settings.TextColor);
        Assert.Null(vm.ColorError);
        Assert.Equal(2, applies);
    }

    [Fact]
    public void Transparent_colours_are_rejected_with_a_reason()
    {
        var vm = Make();

        vm.BackgroundHex = "#00112233";
        vm.TextHex = "#10FFFFFF";

        Assert.Equal(AppSettings.DefaultBackground, settings.BackgroundColor);
        Assert.Null(settings.TextColor);
        Assert.Contains("transparent", vm.ColorError);
        Assert.Equal(0, applies);
    }

    [Fact]
    public void Empty_text_colour_means_follow()
    {
        settings.TextColor = "#FF111111";
        var vm = Make();

        vm.TextHex = "  ";

        Assert.Null(settings.TextColor);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Monitor_options_start_with_primary_and_select_saved()
    {
        settings.MonitorDeviceName = @"\\.\DISPLAY1";
        var vm = Make();

        Assert.Equal(["Primary monitor", "Display 2 (1920×1080)", "Display 1 (2560×1440)"], vm.Monitors.Select(m => m.Label));
        Assert.Equal("Primary monitor", vm.Monitors[0].ToString());
        Assert.Equal(@"\\.\DISPLAY1", vm.SelectedMonitor.DeviceName);

        vm.SelectedMonitor = vm.Monitors[0];
        Assert.Null(settings.MonitorDeviceName);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Move_up_and_down_reorder_widgets_in_settings()
    {
        var vm = Make();
        var volume = vm.Widgets.Single(w => w.Id == WidgetIds.Volume);

        volume.MoveUpCommand.Execute(null);

        Assert.Equal(WidgetIds.Volume, settings.Widgets[4].Id);
        Assert.Equal(WidgetIds.Volume, vm.Widgets[4].Id);
        Assert.Equal(1, applies);

        vm.Widgets[0].MoveUpCommand.Execute(null); // already first: nothing happens
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Disabling_a_widget_applies()
    {
        var vm = Make();

        vm.Widgets.Single(w => w.Id == WidgetIds.Notes).Enabled = false;

        Assert.False(settings.Widgets.Single(w => w.Id == WidgetIds.Notes).Enabled);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Cannot_disable_last_enabled_widget()
    {
        var vm = Make();
        foreach (var row in vm.Widgets.Skip(1))
        {
            row.Enabled = false;
        }
        applies = 0;

        vm.Widgets[0].Enabled = false;

        Assert.True(vm.Widgets[0].Enabled);
        Assert.True(settings.Widgets[0].Enabled);
        Assert.Equal(0, applies);
    }

    [Fact]
    public void Start_with_windows_reads_and_writes_registration()
    {
        var vm = Make();
        Assert.False(vm.StartWithWindows);

        vm.StartWithWindows = true;

        Assert.True(startup.IsEnabled);
        Assert.True(vm.StartWithWindows);
    }

    [Fact]
    public void Behaviour_settings_apply_and_hide_again_is_clamped()
    {
        var vm = Make();

        vm.HoverToShow = true;
        vm.HideInFullScreen = false;
        vm.AlertSound = false;
        vm.HideAgainSeconds = 99;

        Assert.True(settings.HoverToShow);
        Assert.False(settings.HideInFullScreen);
        Assert.False(settings.AlertSound);
        Assert.Equal(60, settings.HideAgainSeconds);
        Assert.Equal(4, applies);
    }

    [Fact]
    public void Timer_minutes_are_clamped()
    {
        var vm = Make();

        vm.WorkMinutes = 0;
        vm.LongBreakMinutes = 500;
        vm.RoundsBeforeLongBreak = 40;

        Assert.Equal(1, settings.Timer.WorkMinutes);
        Assert.Equal(180, settings.Timer.LongBreakMinutes);
        Assert.Equal(12, settings.Timer.RoundsBeforeLongBreak);
        Assert.Equal(1, vm.WorkMinutes);
    }

    [Fact]
    public void Add_valid_clock_and_reject_invalid()
    {
        var vm = Make();

        vm.NewClockId = " Asia/Tokyo ";
        vm.AddClockCommand.Execute(null);
        Assert.Equal(["Asia/Tokyo"], settings.WorldClockTimeZoneIds);
        Assert.Equal("", vm.NewClockId);
        Assert.Null(vm.ClockError);

        vm.NewClockId = "Mars/Base";
        vm.AddClockCommand.Execute(null);
        Assert.NotNull(vm.ClockError);

        vm.NewClockId = "Asia/Tokyo";
        vm.AddClockCommand.Execute(null);
        Assert.Single(settings.WorldClockTimeZoneIds);
    }

    [Fact]
    public void Remove_clock_applies()
    {
        settings.WorldClockTimeZoneIds = ["Asia/Tokyo", "Europe/London"];
        var vm = Make();

        vm.RemoveClockCommand.Execute("Asia/Tokyo");

        Assert.Equal(["Europe/London"], settings.WorldClockTimeZoneIds);
        Assert.Equal(["Europe/London"], vm.WorldClocks);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Widget_rows_include_inbox_and_shelf_but_no_ai_sessions_page()
    {
        var vm = Make();

        Assert.Contains(vm.Widgets, w => w.Id == "shelf" && w.DisplayName == "File Drop Shelf");
        Assert.Contains(vm.Widgets, w => w.Id == "inbox" && w.DisplayName == "Inbox");
        Assert.DoesNotContain(vm.Widgets, w => w.Id == WidgetIds.Claude); // merged into General
    }

    [Fact]
    public void Ai_session_alerts_toggle_writes_setting_and_applies()
    {
        var vm = Make();
        Assert.True(vm.AiSessionAlerts); // on until the user turns it off

        vm.AiSessionAlerts = false;

        Assert.False(settings.AiSessionAlerts);
        Assert.Equal(1, applies);

        vm.AiSessionAlerts = false; // no change, no extra apply
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Widget_rows_label_clock_as_general_clock_and_apps()
    {
        var vm = Make();

        Assert.Contains(vm.Widgets, w => w.Id == WidgetIds.Clock && w.DisplayName == "General (clock & apps)");
    }

    [Fact]
    public void SelectedSection_defaults_to_general_and_notifies_on_change()
    {
        var vm = Make();
        Assert.Equal(SettingsSection.General, vm.SelectedSection);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.SelectedSection = SettingsSection.Appearance;
        Assert.Equal(SettingsSection.Appearance, vm.SelectedSection);
        Assert.Contains(nameof(SettingsViewModel.SelectedSection), changed);
    }

    [Fact]
    public void Switching_to_notch_or_changing_monitor_clears_saved_floating_anchor()
    {
        settings.Shape = IslandShape.Floating;
        settings.FloatingCenterXDip = 500;
        settings.FloatingTopDip = 300;
        var vm = Make();

        vm.Shape = IslandShape.Notch;
        Assert.Null(settings.FloatingCenterXDip);
        Assert.Null(settings.FloatingTopDip);

        settings.Shape = IslandShape.Floating;
        settings.FloatingCenterXDip = 500;
        settings.FloatingTopDip = 300;
        vm.SelectedMonitor = vm.Monitors[2];

        Assert.Null(settings.FloatingCenterXDip);
        Assert.Null(settings.FloatingTopDip);
    }

    [Fact]
    public void SyncFromSettings_refreshes_shape_and_monitor_without_reapplying()
    {
        var vm = Make();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        settings.Shape = IslandShape.Floating;
        settings.MonitorDeviceName = @"\\.\DISPLAY1";
        vm.SyncFromSettings();

        Assert.Equal(IslandShape.Floating, vm.Shape);
        Assert.Equal(@"\\.\DISPLAY1", vm.SelectedMonitor.DeviceName);
        Assert.Contains(nameof(SettingsViewModel.Shape), changed);
        Assert.Contains(nameof(SettingsViewModel.SelectedMonitor), changed);
        Assert.Equal(0, applies);
    }

    [Fact]
    public void SyncFromSettings_refreshes_widget_enabled_toggles_without_reapplying()
    {
        var vm = Make();
        var inboxRow = vm.Widgets.Single(w => w.Id == WidgetIds.Inbox);
        Assert.True(inboxRow.Enabled);

        var rowChanged = new List<string?>();
        inboxRow.PropertyChanged += (_, e) => rowChanged.Add(e.PropertyName);

        settings.Widgets.Single(w => w.Id == WidgetIds.Inbox).Enabled = false;
        vm.SyncFromSettings();

        Assert.False(inboxRow.Enabled);
        Assert.Contains(nameof(WidgetRowViewModel.Enabled), rowChanged);
        Assert.Equal(0, applies);
    }

    [Fact]
    public void Monitor_match_ignores_case_on_init_and_sync()
    {
        settings.MonitorDeviceName = @"\\.\display1";
        var vm = Make();

        Assert.Equal(@"\\.\DISPLAY1", vm.SelectedMonitor.DeviceName);

        settings.MonitorDeviceName = @"\\.\display2";
        vm.SyncFromSettings();

        Assert.Equal(@"\\.\DISPLAY2", vm.SelectedMonitor.DeviceName);
        Assert.Equal(0, applies);
    }

    [Fact]
    public void SyncFromSettings_refreshes_monitor_list_when_new_monitor_appears_while_open()
    {
        // Settings opened while only Display 2 was reported.
        var vm = new SettingsViewModel(settings, startup, [Display2], _ => applies++);
        Assert.Equal("Primary monitor", vm.SelectedMonitor.Label);

        // Second monitor is now connected and the island was dragged onto it.
        settings.MonitorDeviceName = Display1.DeviceName;
        vm.SyncFromSettings([Display2, Display1]);

        Assert.Equal(3, vm.Monitors.Count);
        Assert.Equal(Display1.DeviceName, vm.SelectedMonitor.DeviceName);
        Assert.Equal("Display 1 (2560×1440)", vm.SelectedMonitor.Label);
        Assert.Equal(0, applies);
    }

    private sealed class FakeStatusLine : IAiStatusLineController
    {
        public HashSet<string> InstalledClis { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Connected { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? FailNextWith { get; set; }

        public string? ResolveCliExecutablePath(string providerId) =>
            InstalledClis.Contains(providerId) ? $@"C:\fake\{providerId}.exe" : null;

        public bool IsCliInstalled(string providerId) => InstalledClis.Contains(providerId);

        public bool IsConnected(string providerId) => Connected.Contains(providerId);

        public bool Connect(string providerId, out string? error)
        {
            if (FailNextWith is not null)
            {
                error = FailNextWith;
                FailNextWith = null;
                return false;
            }
            error = null;
            Connected.Add(providerId);
            return true;
        }

        public bool Disconnect(string providerId, out string? error)
        {
            error = null;
            Connected.Remove(providerId);
            return true;
        }
    }

    [Fact]
    public void Ai_limits_statusline_toggles_are_disabled_with_install_hints_until_cli_is_installed()
    {
        var statusLine = new FakeStatusLine();
        var vm = new SettingsViewModel(settings, startup, [Display2, Display1], _ => applies++, statusLine);

        Assert.False(vm.IsClaudeCliInstalled);
        Assert.False(vm.IsAntigravityCliInstalled);
        Assert.False(vm.ClaudeStatusLineConnected);
        Assert.False(vm.AntigravityStatusLineConnected);
        Assert.Contains("Install Claude Code CLI", vm.ClaudeStatusLineHint);
        Assert.Contains("Install agy CLI", vm.AntigravityStatusLineHint);

        // Attempting to toggle while CLI is uninstalled is ignored.
        vm.ClaudeStatusLineConnected = true;
        vm.AntigravityStatusLineConnected = true;
        Assert.False(vm.ClaudeStatusLineConnected);
        Assert.False(vm.AntigravityStatusLineConnected);
        Assert.Empty(statusLine.Connected);
        Assert.Equal(0, applies);
    }

    [Fact]
    public void Ai_limits_settings_and_statusline_toggles_are_exposed_and_applied()
    {
        var statusLine = new FakeStatusLine();
        statusLine.InstalledClis.Add("claude");
        statusLine.InstalledClis.Add("antigravity");

        var vm = new SettingsViewModel(settings, startup, [Display2, Display1], _ => applies++, statusLine);
        Assert.Contains(vm.Widgets, w => w.Id == WidgetIds.AiLimits && w.DisplayName == "AI Limits");
        Assert.True(vm.IsClaudeCliInstalled);
        Assert.True(vm.IsAntigravityCliInstalled);
        Assert.Contains("~/.claude/settings.json", vm.ClaudeStatusLineHint);
        Assert.Contains("~/.gemini/antigravity-cli/settings.json", vm.AntigravityStatusLineHint);

        vm.AiLimitPeeksEnabled = false;
        vm.AiShowRemainingPercent = false;
        vm.AiBackgroundProbeEnabled = true;
        Assert.False(settings.AiLimits.LimitPeeksEnabled);
        Assert.False(settings.AiLimits.ShowRemainingPercent);
        Assert.True(settings.AiLimits.BackgroundProbeEnabled);

        vm.ClaudeStatusLineConnected = true;
        vm.AntigravityStatusLineConnected = true;
        Assert.True(vm.ClaudeStatusLineConnected);
        Assert.True(vm.AntigravityStatusLineConnected);
        Assert.False(settings.AiLimits.ClaudeStatusLineUserDisabled);
        Assert.Null(vm.StatusLineError);
        Assert.Equal(5, applies);

        // Turning off records explicit user opt-out so startup won't re-enable it.
        vm.ClaudeStatusLineConnected = false;
        Assert.True(settings.AiLimits.ClaudeStatusLineUserDisabled);

        statusLine.FailNextWith = "Could not find Isla.Hook.exe";
        vm.ClaudeStatusLineConnected = true;
        Assert.False(vm.ClaudeStatusLineConnected);
        Assert.Equal("Could not find Isla.Hook.exe", vm.StatusLineError);
    }

    [Fact]
    public void ShowWelcomeCommand_invokes_callback()
    {
        var opened = 0;
        var vm = new SettingsViewModel(settings, startup, [Display2, Display1], _ => applies++, onShowWelcome: () => opened++);

        vm.ShowWelcomeCommand.Execute(null);

        Assert.Equal(1, opened);
    }

    [Fact]
    public async Task Update_commands_reflect_AppUpdateService_state()
    {
        var restarted = false;
        var updateService = new AppUpdateService(
            currentVersion: "1.0.0",
            hasPackageIdentity: false,
            isVelopackInstalled: true,
            checkForUpdateAsync: () => Task.FromResult<string?>("1.2.0"),
            downloadUpdateAsync: () => Task.CompletedTask,
            applyAndRestart: () => restarted = true);

        var vm = new SettingsViewModel(settings, startup, [Display2, Display1], _ => applies++, updateService: updateService);
        Assert.Equal("v1.0.0", vm.AppVersionText);
        Assert.True(vm.CanCheckForUpdates);
        Assert.False(vm.IsUpdateReady);

        await vm.CheckUpdatesCommand.ExecuteAsync(null);
        Assert.True(vm.IsUpdateReady);
        Assert.Contains("1.2.0", vm.UpdateStatusText);

        vm.RestartToUpdateCommand.Execute(null);
        Assert.True(restarted);
    }

    [Fact]
    public void Dynamic_module_widgets_use_registered_display_names_and_can_be_reordered()
    {
        settings.Widgets.Add(new WidgetSetting { Id = "pro.shelf", Enabled = true });
        var extraNames = new Dictionary<string, string> { ["pro.shelf"] = "File Drop Shelf" };

        var vm = new SettingsViewModel(settings, startup, [Display2, Display1], _ => applies++, extraWidgetNames: extraNames);

        var row = Assert.Single(vm.Widgets, w => w.Id == "pro.shelf");
        Assert.Equal("File Drop Shelf", row.DisplayName);
        row.MoveUpCommand.Execute(null);
        Assert.Equal("pro.shelf", settings.Widgets[^2].Id);
        Assert.False(vm.HasLicenseSection);
    }

    private sealed class FakeLicenseProvider(Action? manage) : Isla.Modules.ILicenseStatusProvider
    {
        public string PlanDisplayName => "Isla Pro";
        public bool IsLicensed => true;
        public string StatusSummary => "Lifetime license active";
        public Action? ManageLicenseAction => manage;
    }

    [Fact]
    public void License_provider_exposes_plan_status_and_manage_command()
    {
        var managed = 0;
        var vm = new SettingsViewModel(
            settings,
            startup,
            [Display2, Display1],
            _ => applies++,
            licenseProvider: new FakeLicenseProvider(() => managed++));

        Assert.True(vm.HasLicenseSection);
        Assert.Equal("Isla Pro", vm.LicensePlanName);
        Assert.Equal("Lifetime license active", vm.LicenseStatusSummary);
        Assert.True(vm.HasManageLicenseAction);
        vm.ManageLicenseCommand.Execute(null);
        Assert.Equal(1, managed);
    }

    [Fact]
    public void Approve_switch_defaults_on_and_saves()
    {
        var dir = Path.Combine(Path.GetTempPath(), "IslaApproveSettingTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var svc = new SettingsService(dir);
            var loaded = svc.Load();
            Assert.True(loaded.ApproveFromIsland);

            var savedCount = 0;
            var vm = new SettingsViewModel(loaded, startup, [Display2, Display1], s =>
            {
                savedCount++;
                svc.Save(s);
            });

            Assert.True(vm.ApproveFromIsland);

            vm.ApproveFromIsland = false;
            Assert.False(loaded.ApproveFromIsland);
            Assert.Equal(1, savedCount);
            Assert.False(svc.Load().ApproveFromIsland);

            vm.ApproveFromIsland = false; // no change, no extra save
            Assert.Equal(1, savedCount);

            vm.ApproveFromIsland = true;
            Assert.True(loaded.ApproveFromIsland);
            Assert.Equal(2, savedCount);
            Assert.True(svc.Load().ApproveFromIsland);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
