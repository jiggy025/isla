using System.Windows;
using Isla.Interop;
using Isla.Onboarding;
using Isla.Settings;

namespace Isla.Tests;

// A "smoke test": doesn't check behaviour, just that the window's XAML loads
// (bad bindings to missing styles/converters would throw here, not at compile time).
public class SettingsWindowSmokeTests
{
    private sealed class FakeStartup : IStartupRegistration
    {
        public bool IsEnabled => false;
        public void SetEnabled(bool enabled) { }
    }

    [Fact]
    public void Settings_window_loads_with_app_resources()
    {
        Exception? failure = null;

        // WPF windows need an STA thread (the threading model WPF's UI uses).
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent(); // loads SharedStyles + WidgetTemplates, no OnStartup

                var monitors = new[] { new MonitorInfo(@"\\.\DISPLAY1", new Int32Rect(0, 0, 1920, 1080), true, 1.0) };
                var vm = new SettingsViewModel(new AppSettings(), new FakeStartup(), monitors, _ => { });
                var window = new SettingsWindow(vm, () => { }, () => { });
                Assert.Equal(WindowStyle.None, window.WindowStyle);
                foreach (var section in Enum.GetValues<SettingsSection>())
                {
                    vm.SelectedSection = section;
                    window.Measure(new Size(520, 560));
                    window.Arrange(new Rect(0, 0, 520, 560));
                }
                window.Close();

                var onboardingVm = new OnboardingViewModel(
                    new AppSettings(),
                    new FakeStartup(),
                    aiToolsDetected: false,
                    onPreview: _ => { },
                    onCompleted: _ => { });
                var onboardingWin = new OnboardingWindow(onboardingVm);
                Assert.Equal(WindowStyle.None, onboardingWin.WindowStyle);
                onboardingWin.Measure(new Size(460, 520));
                onboardingWin.Arrange(new Rect(0, 0, 460, 520));
                onboardingWin.Close();

                app.Shutdown();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }
}
