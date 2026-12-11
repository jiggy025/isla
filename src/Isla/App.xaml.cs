using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Isla.Hook;
using Isla.Interop;
using Isla.Island;
using Isla.Modules;
using Isla.Onboarding;
using Isla.Settings;
using Isla.Updates;
using Isla.Widgets;
using Isla.Widgets.AiLimits;
using Isla.Widgets.Claude;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.General;
using Isla.Widgets.Inbox;
using Isla.Widgets.Launcher;
using Isla.Audio;
using Isla.Widgets.Clipboard;
using Isla.Widgets.Notes;
using Isla.Widgets.NowPlaying;
using Isla.Widgets.Shelf;
using Isla.Widgets.Timer;
using Isla.Widgets.Volume;
using Microsoft.Win32;

namespace Isla;

/// <summary>
/// The "composition root": the one place that creates the real services and
/// plugs them together. Everything else just receives what it needs through
/// its constructor (dependency injection by hand, no framework needed).
/// </summary>
public partial class App : Application
{
    private readonly ErrorLog errorLog = new(SettingsService.DefaultFolder);
    private Mutex? singleInstance;
    private IslandWindow? window;
    private AppSettings settings = new();
    private MonitorInfo? currentMonitor;
    private ClockBatteryWidgetViewModel? clock;
    private DispatcherTimer? clockTimer;
    private bool hiddenForFullScreen;

    private WindowsMediaSource? mediaSource;
    private NowPlayingWidgetViewModel? media;
    private WasapiSpectrumSource? spectrumSource;
    private NAudioSoundPlayer? soundPlayer;
    private Win32ClipboardWatcher? clipboardWatcher;
    private CoreAudioMixer? audioMixer;
    private FocusTimerViewModel? timer;
    private NotesWidgetViewModel? notes;
    private SettingsService settingsService = new(SettingsService.DefaultFolder);
    private IslandViewModel? island;
    private SettingsViewModel? settingsViewModel;
    private SettingsWindow? settingsWindow;
    private OnboardingWindow? onboardingWindow;
    private ClipboardHistoryViewModel? clipboard;
    private WindowsNotificationSource? notificationSource;
    private InboxWidgetViewModel? inbox;
    private ClaudePipeServer? claudePipe;
    private ClaudeCodeWidgetViewModel? claude;
    private DispatcherTimer? claudePruneTimer;
    private FileAiHookController? aiHookController;
    private FileAiStatusLineController? aiStatusLineController;
    private ProcessAiLimitsCliProber? aiCliProber;
    private AiLimitsWidgetViewModel? aiLimits;
    private ShellProcessLauncher? appShellLauncher;
    private AppUpdateService? appUpdateService;
    private DispatcherTimer? aiLimitsTimer;
    private Win32RecentAppsTracker? recentApps;
    private GeneralSpaceViewModel? general;
    private ModuleHost? moduleHost;

    // "async void" is normally avoided, but it's the accepted exception for event
    // handlers and overrides like this one. Any exception still reaches the
    // DispatcherUnhandledException safety net.
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        InstallSafetyNet();

        // A named mutex is a system-wide flag. If another Isla already holds it,
        // this copy quietly exits (e.g. startup entry + manual launch).
        singleInstance = new Mutex(initiallyOwned: true, @"Local\Isla.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        var folder = SettingsService.DefaultFolder;
        var systemClock = new SystemClock();

        settingsService = new SettingsService(folder);

        // Load optional out-of-tree modules (community plugins or closed-source Isla Pro packs)
        // before settings normalization so saved order and enabled toggles for module widgets persist.
        var moduleContext = new IslaModuleContext(
            folder,
            () => settings,
            systemClock,
            errorLog,
            () => settings.AlertSound,
            () => settingsService.Save(settings));
        moduleHost = ModuleLoader.LoadFromDirectory(ModuleLoader.DefaultModulesDirectory, moduleContext);
        foreach (var dict in moduleHost.Templates)
        {
            Resources.MergedDictionaries.Add(dict);
        }

        settings = settingsService.Load(moduleHost.WidgetDescriptors);

        clock = new ClockBatteryWidgetViewModel(systemClock, CreateBatteryProvider(), settings.WorldClockTimeZoneIds);
        var shellLauncher = new ShellProcessLauncher();
        appShellLauncher = shellLauncher;
        var launcher = new LauncherWidgetViewModel(
            settings.LauncherItems,
            shellLauncher,
            t => File.Exists(t) || Directory.Exists(t),
            iconFor: IconProvider.GetIcon);

        // Pin/unpin saves straight away: no need to touch settings.json or restart.
        launcher.ItemsChanged += (_, _) =>
        {
            settings.LauncherItems = [.. launcher.Items];
            settingsService.Save(settings);
        };

        // Connecting to Windows' media API is async; it never throws (see CreateAsync).
        mediaSource = await WindowsMediaSource.CreateAsync(errorLog);
        spectrumSource = new WasapiSpectrumSource(errorLog);
        media = new NowPlayingWidgetViewModel(mediaSource, systemClock, BytesToImage, spectrumSource, appInfoFor: ShellMediaAppLookup.Lookup);
        media.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(NowPlayingWidgetViewModel.IsPlaying))
            {
                SyncMediaVisualizer();
            }
        };

        // ---- Stage 3a widgets ----

        soundPlayer = new NAudioSoundPlayer(errorLog);
        timer = new FocusTimerViewModel(systemClock, soundPlayer, settings.Timer, () => settings.AlertSound);

        notes = new NotesWidgetViewModel(new FileNotesStore(folder), errorLog);

        clipboardWatcher = new Win32ClipboardWatcher(errorLog);
        clipboard = new ClipboardHistoryViewModel(clipboardWatcher, new EncryptedPinStore(folder), systemClock, BytesToImage);

        audioMixer = new CoreAudioMixer(errorLog);
        audioMixer.DefaultDeviceChanged += (_, _) =>
        {
            soundPlayer.Restart(); // noise follows your headphones
            spectrumSource?.Restart();
        };
        var volume = new VolumeMixerViewModel(audioMixer, IconProvider.GetIcon);

        StartTimerTicks(timer);
        StartNotesAutosave(notes);
        StartClipboardAgeTicks(clipboard);

        // ---- Stage 4 widgets ----
        notificationSource = WindowsNotificationSource.CreateUnstarted(shellLauncher, errorLog);
        inbox = new InboxWidgetViewModel(
            notificationSource,
            new WindowsDoNotDisturbProvider(),
            BytesToImage,
            () => OpenUri(shellLauncher, "ms-settings:privacy-notifications"),
            hideWidget: () =>
            {
                var row = settings.Widgets.FirstOrDefault(w => w.Id == WidgetIds.Inbox);
                if (row is not null && row.Enabled && settings.Widgets.Count(w => w.Enabled) > 1)
                {
                    row.Enabled = false;
                    ApplySettings(settings, save: true);
                    settingsViewModel?.SyncFromSettings();
                }
            },
            clock: systemClock);
        StartInboxAgeTicks(inbox);

        claudePipe = new ClaudePipeServer(ClaudePipeServer.DefaultPipeName, errorLog);
        claude = new ClaudeCodeWidgetViewModel(claudePipe, systemClock, soundPlayer, () => settings.AlertSound)
        {
            IsApproveEnabled = settings.ApproveFromIsland ?? true,
        };

        var statusLineController = new FileAiStatusLineController();
        var aiLimitsEnabledAtStart = settings.Widgets.Any(w => w.Id == WidgetIds.AiLimits && w.Enabled);
        if (settings.OnboardingCompleted && aiLimitsEnabledAtStart)
        {
            statusLineController.EnsureDefaultConnections(settings.AiLimits);
        }
        aiStatusLineController = statusLineController;
        var cliProber = new ProcessAiLimitsCliProber(statusLineController);
        aiCliProber = cliProber;
        aiLimits = new AiLimitsWidgetViewModel(
            [
                new StatusLineCacheUsageProvider("antigravity", "Antigravity", () => settings.AiLimits, aiStatusLineController, isAuthLoggedIn: cliProber.IsAuthLoggedIn),
                new StatusLineCacheUsageProvider("claude", "Claude", () => settings.AiLimits, aiStatusLineController, isAuthLoggedIn: cliProber.IsAuthLoggedIn),
                new CodexUsageProvider(getSettings: () => settings.AiLimits),
            ],
            systemClock,
            cliProber,
            HandleAiProviderActionAsync);
        claudePipe.EventReceived += (_, evt) =>
        {
            if (string.Equals(evt.EventName, HookFraming.RateLimitsUpdatedEventName, StringComparison.Ordinal))
            {
                aiLimits.Refresh();
            }
        };

        claudePipe.Start(); // subscribe ClaudeCodeWidgetViewModel and AI usage tracker first so no early event is missed
        StartClaudePruneTimer(claude);
        StartAiLimitsRefreshTimer(aiLimits);

        // Construct on the WPF UI thread so WINEVENT_OUTOFCONTEXT delivers callbacks directly on it.
        recentApps = new Win32RecentAppsTracker(errorLog);
        var notificationCatalog = new WindowsNotificationAppCatalog(recentApps);
        var hookController = new FileAiHookController();
        aiHookController = hookController;
        SyncClaudeApproval(settings, claude, hookController, onStartup: true, log: errorLog);
        general = new GeneralSpaceViewModel(
            clock,
            recentApps,
            notificationSource,
            claude,
            new Win32WindowActivator(),
            BytesToImage,
            settings.GeneralApps,
            notificationCatalog,
            hookController,
            shellLauncher,
            WindowsNotificationAppCatalog.TryLoadIconFromPath,
            aumid => ShellMediaAppLookup.Lookup(aumid)?.Icon);
        general.WindowActivated += (_, _) => window?.SuppressRestoreFocus();
        general.WatchedAppsChanged += (_, _) =>
        {
            settings.GeneralApps = [.. general.WatchedApps];
            settingsService.Save(settings);
        };

        var shelf = new FileDropShelfWidgetViewModel(
            new FileShelfStore(folder),
            shellLauncher,
            t => File.Exists(t) || Directory.Exists(t),
            Directory.Exists,
            iconFor: IconProvider.GetIcon,
            copyText: text => System.Windows.Clipboard.SetText(text));

        IWidget[] builtInWidgets = [general, media, timer, notes, clipboard, volume, shelf, launcher, inbox, claude, aiLimits];
        island = new IslandViewModel([.. builtInWidgets, .. moduleHost.AllWidgets]);
        AttachClaudePeekAutoEnd(island, claude);
        // The AI sessions widget has no page: clicking its pill or peek opens General
        // (PagelessTargetId) and we show the list of the agent that needs you.
        island.PagelessWidgetOpened += (_, widget) =>
        {
            if (widget == claude && island.SelectedWidget == general && claude.FocusAgentKey is { } agentKey)
            {
                general.OpenAgentList(agentKey);
            }
        };
        island.StateChanged += (_, _) =>
        {
            SyncGeneralExpanded();
            SyncMediaVisualizer();
            SyncAiLimitsExpanded();
        };
        island.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IslandViewModel.SelectedWidget))
            {
                SyncGeneralExpanded();
                SyncAiLimitsExpanded();
            }
            else if (args.PropertyName == nameof(IslandViewModel.CollapsedWidget))
            {
                SyncMediaVisualizer();
            }
        };

        window = new IslandWindow(island, settings.Shape);
        window.SettingsRequested += (_, _) => ShowSettings();
        window.QuitRequested += (_, _) => Shutdown();
        window.PlacementInvalidated += (_, _) => Replace();
        window.PlacementCommitted += OnPlacementCommitted;
        // Apply (colours, widgets, shape, monitor, behaviour; also places the window)
        // but don't save: the file may not have loaded (then we're on defaults) and
        // rewriting it on every start would also strip any // comments you added.
        ApplySettings(settings, save: false);
        window.Show();
        SyncMediaVisualizer();
        if (settings.OnboardingCompleted && settings.AiLimits.BackgroundProbeEnabled && aiLimitsEnabledAtStart)
        {
            _ = aiLimits.ProbeAndRefreshAsync(force: true);
        }
        else
        {
            _ = aiLimits.RefreshAsync();
        }

        if (!settings.OnboardingCompleted)
        {
            ShowOnboarding();
        }

        appUpdateService = AppUpdateService.CreateDefault(log: errorLog);
        if (appUpdateService.IsUpdateSupported)
        {
            _ = CheckUpdatesAfterStartupAsync(appUpdateService);
        }

        StartClockTimer();
        StartFullScreenWatcher();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.TimeChanged += OnTimeChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        // Self-repair: if this install has no package identity and nothing is registered,
        // register it in the background. Identity only applies to later launches, so the
        // Inbox turns on the next time Isla starts.
        _ = Task.Run(() =>
        {
            try
            {
                SparsePackageSetup.Repair(PackageIdentity.HasIdentity, AppContext.BaseDirectory, new WindowsPackageRegistry());
            }
            catch (Exception ex)
            {
                errorLog.Append(ex);
            }
        });

        // Request notification access after the island and pipe server are live so
        // Windows' modal permission prompt never blocks startup.
        await notificationSource.RequestAccessAsync();
    }

    /// <summary>
    /// Opens the settings window, or brings the already-open one to the front:
    /// there's only ever one.
    /// </summary>
    private void ShowSettings()
    {
        if (settingsWindow is not null)
        {
            if (settingsWindow.WindowState == WindowState.Minimized)
            {
                settingsWindow.WindowState = WindowState.Normal; // Activate() alone won't un-minimize
            }
            settingsWindow.Activate();
            return;
        }

        var vm = new SettingsViewModel(
            settings,
            new RegistryStartupRegistration(),
            MonitorService.GetMonitors(),
            ApplySettings,
            aiStatusLineController,
            providerId => _ = aiLimits?.ProbeProviderAndRefreshAsync(providerId, force: true),
            ShowOnboarding,
            appUpdateService,
            moduleHost?.WidgetDisplayNames,
            moduleHost?.LicenseProvider);
        settingsViewModel = vm;
        settingsWindow = new SettingsWindow(vm, () => OpenSettingsFile(settingsService.FilePath), () => Shutdown());
        settingsWindow.Closed += (_, _) =>
        {
            vm.Detach();
            settingsWindow = null;
            settingsViewModel = null;
        };
        settingsWindow.Show();
        settingsWindow.Activate();
    }

    private void ShowOnboarding()
    {
        if (onboardingWindow is not null)
        {
            onboardingWindow.Activate();
            return;
        }

        var aiDetected = DetectAnyAiToolsInstalled();
        var vm = new OnboardingViewModel(
            settings,
            new RegistryStartupRegistration(),
            aiDetected,
            onPreview: s => ApplySettings(s, save: false),
            onCompleted: s =>
            {
                if (s.Widgets.Any(w => w.Id == WidgetIds.AiLimits && w.Enabled))
                {
                    aiStatusLineController?.EnsureDefaultConnections(s.AiLimits);
                }
                ApplySettings(s, save: true);
                if (s.AiLimits.BackgroundProbeEnabled && s.Widgets.Any(w => w.Id == WidgetIds.AiLimits && w.Enabled))
                {
                    _ = aiLimits?.ProbeAndRefreshAsync(force: true);
                }
            });

        onboardingWindow = new OnboardingWindow(vm);
        onboardingWindow.Closed += (_, _) => onboardingWindow = null;
        onboardingWindow.Show();
        onboardingWindow.Activate();
    }

    private bool DetectAnyAiToolsInstalled()
    {
        if (aiStatusLineController?.IsCliInstalled("claude") == true
            || aiStatusLineController?.IsCliInstalled("antigravity") == true)
        {
            return true;
        }

        var codexDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".codex",
            "sessions");
        return Directory.Exists(codexDir);
    }

    private async Task HandleAiProviderActionAsync(string providerId, AiProviderActionKind actionKind)
    {
        switch (actionKind)
        {
            case AiProviderActionKind.InstallCli:
                if (appShellLauncher is not null)
                {
                    var url = string.Equals(providerId, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase)
                        ? "https://antigravity.google/docs/cli"
                        : "https://code.claude.com/docs/en/overview";
                    OpenUri(appShellLauncher, url);
                }
                break;

            case AiProviderActionKind.ConnectStatusLine:
                if (aiStatusLineController is not null && aiStatusLineController.Connect(providerId, out _))
                {
                    if (string.Equals(providerId, HookFraming.DefaultAgent, StringComparison.OrdinalIgnoreCase))
                    {
                        settings.AiLimits.ClaudeStatusLineUserDisabled = false;
                    }
                    else if (string.Equals(providerId, HookFraming.AntigravityAgent, StringComparison.OrdinalIgnoreCase))
                    {
                        settings.AiLimits.AntigravityStatusLineUserDisabled = false;
                    }
                    settingsService.Save(settings);
                    if (aiLimits is not null)
                    {
                        await aiLimits.ProbeProviderAndRefreshAsync(providerId, force: true);
                    }
                }
                break;

            case AiProviderActionKind.SignInCli:
                if (aiCliProber is not null)
                {
                    await aiCliProber.SignInAsync(providerId);
                }
                break;
        }
    }

    private void OnPlacementCommitted(object? sender, IslandPlacementCommitEventArgs e)
    {
        var previousMonitorDeviceName = currentMonitor?.DeviceName;
        currentMonitor = e.Monitor;
        settings.Shape = e.Shape;
        settings.MonitorDeviceName = IslandDragRules.ResolveCommittedMonitorDeviceName(
            settings.MonitorDeviceName,
            previousMonitorDeviceName,
            e.Monitor);
        settings.FloatingCenterXDip = e.FloatingAnchorDip?.X;
        settings.FloatingTopDip = e.FloatingAnchorDip?.Y;
        settingsService.Save(settings);
        settingsViewModel?.SyncFromSettings(MonitorService.GetMonitors());
    }

    /// <summary>
    /// Applies every setting to the running island and saves the file. Safe to
    /// call any number of times (idempotent): it sets things, it doesn't toggle them.
    /// </summary>
    private void ApplySettings(AppSettings s) => ApplySettings(s, save: true);

    private void ApplySettings(AppSettings s, bool save)
    {
        // Colours: the four theme brushes every view uses (DynamicResource → live).
        ThemeColors.TryParse(s.BackgroundColor, out var background);
        var text = s.TextColor is not null && ThemeColors.TryParse(s.TextColor, out var chosen)
            ? chosen
            : ThemeColors.AutoText(background);
        ThemeColors.Apply(Resources, background, text);
        media?.SetPillBackground(background);

        if (window is not null && island is not null && clock is not null)
        {
            window.ApplyShape(s.Shape);
            Replace(); // monitor choice
            var aiSessionAlerts = s.AiSessionAlerts ?? true;
            // The AI pill and peek open General's session list, so they need General shown.
            var generalShown = s.Widgets.Any(w => w.Id == WidgetIds.Clock && w.Enabled);
            island.SetVisibleWidgets(
                s.Widgets.Where(w => w.Enabled).Select(w => w.Id).ToList(),
                aiSessionAlerts && generalShown ? [WidgetIds.Claude] : []);
            clock.SetWorldClocks(s.WorldClockTimeZoneIds);
            timer?.RefreshSettings();
            window.ApplyBehaviour(s.HoverToShow, s.HideAgainSeconds);

            // A hidden Clipboard widget also stops recording copies.
            if (clipboard is not null)
            {
                clipboard.IsCapturing = s.Widgets.Any(w => w.Id == WidgetIds.Clipboard && w.Enabled);
            }

            // A hidden Inbox widget suppresses its peeks; AI session alerts have their own switch.
            if (inbox is not null)
            {
                inbox.IsPeekingEnabled = s.Widgets.Any(w => w.Id == WidgetIds.Inbox && w.Enabled);
            }
            if (claude is not null)
            {
                claude.IsAlertingEnabled = aiSessionAlerts;
                SyncClaudeApproval(s, claude, aiHookController, log: errorLog);
            }
            if (aiLimits is not null)
            {
                var aiLimitsEnabled = s.Widgets.Any(w => w.Id == WidgetIds.AiLimits && w.Enabled);
                aiLimits.IsPeekingEnabled = aiLimitsEnabled && s.AiLimits.LimitPeeksEnabled;
                aiLimits.IsBackgroundProbeEnabled = aiLimitsEnabled && s.AiLimits.BackgroundProbeEnabled;
                if (save)
                {
                    _ = aiLimits.RefreshAsync();
                }
            }

            SyncMediaVisualizer();
        }
        // Timer lengths and the alert sound read the same settings object, so
        // they're already live; HideInFullScreen is read by the watcher each tick.

        if (save)
        {
            settingsService.Save(s);
        }
    }

    internal static void AttachClaudePeekAutoEnd(IslandViewModel island, ClaudeCodeWidgetViewModel claude)
    {
        claude.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ClaudeCodeWidgetViewModel.IsActive)
                    or nameof(ClaudeCodeWidgetViewModel.LatestPermission)
                    or null or ""
                && island.State == IslandState.Peek
                && ReferenceEquals(island.PeekWidget, claude)
                && !claude.IsActive
                && claude.LatestPermission is null)
            {
                island.EndPeek();
            }
        };
    }

    internal static void SyncClaudeApproval(
        AppSettings s,
        ClaudeCodeWidgetViewModel? claude,
        IAiHookController? hooks,
        bool onStartup = false,
        ErrorLog? log = null)
    {
        var approveFromIsland = s.ApproveFromIsland ?? true;
        var turnedOn = claude is not null && approveFromIsland && !claude.IsApproveEnabled;
        if (claude is not null)
        {
            claude.IsApproveEnabled = approveFromIsland;
        }

        if ((onStartup ? approveFromIsland : turnedOn)
            && hooks is not null
            && hooks.IsConnected(HookFraming.DefaultAgent)
            && !hooks.EnsurePermissionTimeout(out var err))
        {
            log?.Append(new InvalidOperationException(
                string.IsNullOrWhiteSpace(err)
                    ? "Failed to ensure Claude PermissionRequest hook timeout."
                    : $"Failed to ensure Claude PermissionRequest hook timeout: {err}"));
        }
    }

    private void SyncGeneralExpanded()
    {
        if (island is null || general is null)
        {
            return;
        }

        general.OnIslandExpandedChanged(
            island.State == IslandState.Expanded
            && ReferenceEquals(island.SelectedWidget, general));
    }

    private void SyncMediaVisualizer()
    {
        if (media is null)
        {
            return;
        }

        var shouldVisualize =
            island is not null
            && island.State == IslandState.Collapsed
            && ReferenceEquals(island.CollapsedWidget, media)
            && media.IsPlaying
            && !hiddenForFullScreen
            && SystemParameters.ClientAreaAnimation;

        media.SetVisualizerActive(shouldVisualize);
    }

    private void SyncAiLimitsExpanded()
    {
        if (island is not null && aiLimits is not null
            && island.State == IslandState.Expanded
            && ReferenceEquals(island.SelectedWidget, aiLimits))
        {
            _ = aiLimits.ProbeAndRefreshAsync(force: false);
        }
    }

    private static async Task CheckUpdatesAfterStartupAsync(AppUpdateService service)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            await service.CheckAndDownloadAsync();
        }
        catch
        {
        }
    }

    private void StartAiLimitsRefreshTimer(AiLimitsWidgetViewModel limitsWidget)
    {
        aiLimitsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        aiLimitsTimer.Tick += (_, _) => _ = limitsWidget.ProbeAndRefreshAsync(force: false);
        aiLimitsTimer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        onboardingWindow?.Close();
        settingsWindow?.Close();
        // SystemEvents are static: always unsubscribe, or they keep objects alive.
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.TimeChanged -= OnTimeChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        notes?.SaveIfDirty(); // last chance for anything typed in the final second
        media?.SetVisualizerActive(false);
        spectrumSource?.Dispose();
        mediaSource?.Dispose();
        soundPlayer?.Dispose();
        clipboardWatcher?.Dispose();
        audioMixer?.Dispose();
        claudePruneTimer?.Stop();
        aiLimitsTimer?.Stop();
        claudePipe?.Dispose();
        notificationSource?.Dispose();
        recentApps?.Dispose();
        moduleHost?.Dispose();
        singleInstance?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// Last line of defence for an always-on app: log unexpected errors instead
    /// of silently disappearing. UI-thread errors are marked handled so Isla keeps running.
    /// </summary>
    private void InstallSafetyNet()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            errorLog.Append(args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                errorLog.Append(ex);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            errorLog.Append(args.Exception);
            args.SetObserved();
        };
    }

    /// <summary>
    /// Album-art bytes (PNG/JPEG) to a WPF image. Decoded at 240 px wide so a
    /// big cover doesn't sit in memory at full size; frozen so it's cheap to draw.
    /// </summary>
    private ImageSource? BytesToImage(byte[] bytes)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // read everything now, then the stream can go
            image.DecodePixelWidth = 240;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            errorLog.Append(ex);
            return null; // unreadable art: show the music-note placeholder instead
        }
    }

    private IBatteryProvider CreateBatteryProvider()
    {
        var provider = new PowerManagerBatteryProvider();
        // WinRT raises battery events on a background thread, but WPF objects may
        // only be touched on the UI thread. This wrapper hops over with the Dispatcher.
        return new DispatcherBatteryProvider(provider, Dispatcher);
    }

    /// <summary>
    /// Re-reads the monitors and re-centers the island. Monitors only change on
    /// display/DPI events, so this isn't done on every full-screen check.
    /// If Windows briefly reports no monitors, the last known one is kept.
    /// </summary>
    private void Replace()
    {
        var picked = MonitorPicker.Pick(MonitorService.GetMonitors(), settings.MonitorDeviceName);
        if (picked is not null)
        {
            currentMonitor = picked;
        }
        if (currentMonitor is not null)
        {
            Point? savedAnchor = settings.Shape == IslandShape.Floating
                && settings.FloatingCenterXDip is { } fx
                && settings.FloatingTopDip is { } fy
                ? new Point(fx, fy)
                : null;
            window?.PlaceOn(currentMonitor, savedAnchor);
        }
    }

    /// <summary>Ticks the focus timer every second, but only while it's running.</summary>
    private static void StartTimerTicks(FocusTimerViewModel timer)
    {
        var ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        ticker.Tick += (_, _) => timer.Tick();
        timer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FocusTimerViewModel.IsRunning))
            {
                ticker.IsEnabled = timer.IsRunning; // no ticking (no CPU) while idle or paused
            }
        };
    }

    /// <summary>Saves notes a second after typing stops (the timer only runs while there are changes).</summary>
    private static void StartNotesAutosave(NotesWidgetViewModel notes)
    {
        var saver = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        saver.Tick += (_, _) =>
        {
            notes.SaveIfDirty();
            saver.IsEnabled = notes.IsDirty; // still dirty (save failed)? try again next second
        };
        notes.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NotesWidgetViewModel.Text))
            {
                // Restart the countdown on each keystroke: save 1 s after the LAST one.
                saver.Stop();
                saver.Start();
            }
        };
    }

    /// <summary>
    /// Re-words the clipboard's "x ago" labels every 30 s (labels count whole
    /// minutes, so they're never more than half a minute behind), only while
    /// there are items to label.
    /// </summary>
    private static void StartClipboardAgeTicks(ClipboardHistoryViewModel clipboardHistory)
    {
        var ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        ticker.Tick += (_, _) => clipboardHistory.RefreshAges();
        clipboardHistory.Items.CollectionChanged += (_, _) =>
        {
            ticker.IsEnabled = clipboardHistory.Items.Count > 0; // no ticking (no CPU) with an empty list
        };
        ticker.IsEnabled = clipboardHistory.Items.Count > 0; // saved pins are already in the list
    }

    /// <summary>Same as <see cref="StartClipboardAgeTicks"/>, for the Inbox, only while it has notifications.</summary>
    private static void StartInboxAgeTicks(InboxWidgetViewModel inboxWidget)
    {
        var ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        ticker.Tick += (_, _) => inboxWidget.RefreshAges();
        inboxWidget.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InboxWidgetViewModel.TotalCount))
            {
                ticker.IsEnabled = inboxWidget.TotalCount > 0; // no ticking (no CPU) with an empty inbox
            }
        };
        ticker.IsEnabled = inboxWidget.TotalCount > 0;
    }

    /// <summary>Prunes finished/stale Claude sessions every minute, only while any sessions exist.</summary>
    private void StartClaudePruneTimer(ClaudeCodeWidgetViewModel claudeWidget)
    {
        claudePruneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        claudePruneTimer.Tick += (_, _) => claudeWidget.PruneStale();
        claudeWidget.Sessions.CollectionChanged += (_, _) =>
        {
            claudePruneTimer.IsEnabled = claudeWidget.Sessions.Count > 0; // no ticking (no CPU) with 0 sessions
        };
    }

    private void StartClockTimer()
    {
        // Each tick re-aims at the next whole minute, so the clock never drifts.
        clockTimer = new DispatcherTimer { Interval = ClockSchedule.DelayToNextMinute(DateTime.Now) };
        clockTimer.Tick += (_, _) => RefreshClock();
        clockTimer.Start();
    }

    private void RefreshClock()
    {
        clock?.Refresh();
        if (clockTimer is not null)
        {
            clockTimer.Interval = ClockSchedule.DelayToNextMinute(DateTime.Now);
        }
    }

    private void StartFullScreenWatcher()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        timer.Tick += (_, _) =>
        {
            if (window is null || window.Handle == IntPtr.Zero || currentMonitor is null)
            {
                return;
            }

            // With "Hide in full screen" off, treat nothing as full screen (shows it again if hidden).
            var fullScreen = settings.HideInFullScreen
                && FullScreenDetector.IsForegroundFullScreen(currentMonitor, window.Handle);
            if (fullScreen && !hiddenForFullScreen)
            {
                hiddenForFullScreen = true;
                window.Hide();
                SyncMediaVisualizer();
            }
            else if (!fullScreen && hiddenForFullScreen)
            {
                hiddenForFullScreen = false;
                window.Show();
                WindowStyles.ReassertTopmost(window.Handle);
                SyncMediaVisualizer();
            }
        };
        timer.Start();
    }

    // SystemEvents fire on a background thread: hop to the UI thread first.
    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        Replace();
        settingsViewModel?.SyncFromSettings(MonitorService.GetMonitors());
    });

    private void OnTimeChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(RefreshClock);

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            // After sleep the clock (and maybe the monitors) are stale.
            Dispatcher.BeginInvoke(() =>
            {
                RefreshClock();
                Replace();
            });
        }
    }

    private void OpenSettingsFile(string path)
    {
        try
        {
            new ShellProcessLauncher().Start(path, null);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            try
            {
                // No app associated with .json: fall back to Notepad.
                new ShellProcessLauncher().Start("notepad.exe", $"\"{path}\"");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                errorLog.Append(ex);
            }
        }
    }

    private void OpenUri(IProcessLauncher launcher, string uri)
    {
        try
        {
            launcher.Start(uri, null);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            errorLog.Append(ex);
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
