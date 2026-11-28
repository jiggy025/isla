using System.Windows;
using System.Windows.Threading;
using Isla.Interop;
using Isla.Island;
using Isla.Settings;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.Launcher;
using Microsoft.Win32;

namespace Isla;

/// <summary>
/// The "composition root": the one place that creates the real services and
/// plugs them together. Everything else just receives what it needs through
/// its constructor (dependency injection by hand, no framework needed).
/// </summary>
public partial class App : Application
{
    private Mutex? singleInstance;
    private IslandWindow? window;
    private AppSettings settings = new();
    private bool hiddenForFullScreen;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // A named mutex is a system-wide flag. If another Isla already holds it,
        // this copy quietly exits (e.g. startup entry + manual launch).
        singleInstance = new Mutex(initiallyOwned: true, @"Local\Isla.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        var settingsService = new SettingsService(SettingsService.DefaultFolder);
        settings = settingsService.Load();

        var clock = new ClockBatteryWidgetViewModel(new SystemClock(), CreateBatteryProvider(), settings.WorldClockTimeZoneIds);
        var launcher = new LauncherWidgetViewModel(
            settings.LauncherItems, new ShellProcessLauncher(), t => File.Exists(t) || Directory.Exists(t));
        foreach (var entry in launcher.Entries)
        {
            entry.Icon = IconProvider.GetIcon(entry.Target);
        }

        var island = new IslandViewModel([clock, launcher]);
        window = new IslandWindow(island, settings.Shape);
        window.OpenSettingsRequested += (_, _) => OpenSettingsFile(settingsService.FilePath);
        window.QuitRequested += (_, _) => Shutdown();
        window.PlaceOn(PickMonitor());
        window.Show();

        StartClockTimer(clock);
        StartFullScreenWatcher();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; // static event: always unsubscribe
        singleInstance?.Dispose();
        base.OnExit(e);
    }

    private IBatteryProvider CreateBatteryProvider()
    {
        var provider = new PowerManagerBatteryProvider();
        // WinRT raises battery events on a background thread, but WPF objects may
        // only be touched on the UI thread. This wrapper hops over with the Dispatcher.
        return new DispatcherBatteryProvider(provider, Dispatcher);
    }

    private MonitorInfo PickMonitor() =>
        MonitorPicker.Pick(MonitorService.GetMonitors(), settings.MonitorDeviceName);

    private void StartClockTimer(ClockBatteryWidgetViewModel clock)
    {
        // First tick lands exactly on the next minute, then every 60 s.
        var timer = new DispatcherTimer();
        var now = DateTime.Now;
        timer.Interval = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond);
        timer.Tick += (_, _) =>
        {
            timer.Interval = TimeSpan.FromMinutes(1);
            clock.Refresh();
        };
        timer.Start();
    }

    private void StartFullScreenWatcher()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        timer.Tick += (_, _) =>
        {
            if (window is null || window.Handle == IntPtr.Zero)
            {
                return;
            }

            var fullScreen = FullScreenDetector.IsForegroundFullScreen(PickMonitor(), window.Handle);
            if (fullScreen && !hiddenForFullScreen)
            {
                hiddenForFullScreen = true;
                window.Hide();
            }
            else if (!fullScreen && hiddenForFullScreen)
            {
                hiddenForFullScreen = false;
                window.Show();
                WindowStyles.ReassertTopmost(window.Handle);
            }
        };
        timer.Start();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        // Monitor unplugged / resolution or scaling changed: re-pick and re-center.
        Dispatcher.BeginInvoke(() => window?.PlaceOn(PickMonitor()));

    private static void OpenSettingsFile(string path)
    {
        try
        {
            new ShellProcessLauncher().Start(path, null);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No app associated with .json: fall back to Notepad.
            new ShellProcessLauncher().Start("notepad.exe", $"\"{path}\"");
        }
    }

    /// <summary>Decorator: same interface, but re-raises Changed on the UI thread.</summary>
    private sealed class DispatcherBatteryProvider : IBatteryProvider
    {
        private readonly IBatteryProvider inner;

        public DispatcherBatteryProvider(IBatteryProvider inner, Dispatcher dispatcher)
        {
            this.inner = inner;
            inner.Changed += (s, e) => dispatcher.BeginInvoke(() => Changed?.Invoke(this, e));
        }

        public event EventHandler? Changed;

        public BatteryStatus GetStatus() => inner.GetStatus();
    }
}
