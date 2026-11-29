using Isla.Island;
using Isla.Onboarding;
using Isla.Settings;

namespace Isla.Tests;

public class OnboardingViewModelTests
{
    private sealed class FakeStartup : IStartupRegistration
    {
        public bool IsEnabled { get; private set; }
        public void SetEnabled(bool enabled) => IsEnabled = enabled;
    }

    [Fact]
    public void Everyday_profile_is_default_when_no_ai_tools_detected_and_hides_ai_widgets_on_finish()
    {
        var settings = new AppSettings();
        var startup = new FakeStartup();
        var previews = 0;
        var completedSettings = (AppSettings?)null;
        var completedEventFired = false;

        var vm = new OnboardingViewModel(
            settings,
            startup,
            aiToolsDetected: false,
            onPreview: _ => previews++,
            onCompleted: s => completedSettings = s);
        vm.Completed += (_, _) => completedEventFired = true;

        Assert.False(vm.IncludeAiTools);
        Assert.True(vm.IsEverydaySelected);
        Assert.False(vm.OnboardingCompleted);

        vm.Shape = IslandShape.Floating;
        var light = ThemeColors.Presets.Single(p => p.Name == "Light");
        vm.UsePresetCommand.Execute(light);
        vm.StartWithWindows = true;

        Assert.Equal(IslandShape.Floating, settings.Shape);
        Assert.Equal("#FFF2F2F2", settings.BackgroundColor);
        Assert.Equal("#FF111111", settings.TextColor);
        Assert.Equal(2, previews);
        Assert.True(startup.IsEnabled);

        vm.FinishCommand.Execute(null);

        Assert.True(completedEventFired);
        Assert.Same(settings, completedSettings);
        Assert.True(settings.OnboardingCompleted);
        Assert.False(settings.Widgets.Single(w => w.Id == WidgetIds.Claude).Enabled);
        Assert.False(settings.Widgets.Single(w => w.Id == WidgetIds.AiLimits).Enabled);
        Assert.True(settings.Widgets.Single(w => w.Id == WidgetIds.Clock).Enabled);
        Assert.True(settings.Widgets.Single(w => w.Id == WidgetIds.Media).Enabled);
    }

    [Fact]
    public void Ai_tools_profile_is_preselected_when_cli_detected_and_keeps_ai_widgets_enabled()
    {
        var settings = new AppSettings();
        var startup = new FakeStartup();

        var vm = new OnboardingViewModel(
            settings,
            startup,
            aiToolsDetected: true,
            onPreview: _ => { },
            onCompleted: _ => { });

        Assert.True(vm.IncludeAiTools);
        Assert.False(vm.IsEverydaySelected);

        vm.FinishCommand.Execute(null);

        Assert.True(settings.OnboardingCompleted);
        Assert.True(settings.Widgets.Single(w => w.Id == WidgetIds.Claude).Enabled);
        Assert.True(settings.Widgets.Single(w => w.Id == WidgetIds.AiLimits).Enabled);
    }
}
