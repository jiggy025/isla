using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Interop;
using Isla.Island;
using Isla.Modules;
using Isla.Updates;
using Isla.Widgets.AiLimits;

namespace Isla.Settings;

/// <summary>The four category tabs shown in the redesigned Settings window.</summary>
public enum SettingsSection
{
    General,
    Appearance,
    Widgets,
    Timers,
}

/// <summary>One choice in the monitor dropdown. DeviceName null = "whichever is primary".</summary>
public sealed record MonitorOption(string? DeviceName, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One row in the widget list: on/off checkbox plus ▲▼ buttons.</summary>
public sealed class WidgetRowViewModel : ObservableObject
{
    private readonly SettingsViewModel owner;

    public WidgetRowViewModel(SettingsViewModel owner, string id, string displayName, bool enabled)
    {
        this.owner = owner;
        Id = id;
        DisplayName = displayName;
        this.enabled = enabled;
        MoveUpCommand = new RelayCommand(() => owner.Move(this, -1));
        MoveDownCommand = new RelayCommand(() => owner.Move(this, +1));
    }

    public string Id { get; }
    public string DisplayName { get; }
    public IRelayCommand MoveUpCommand { get; }
    public IRelayCommand MoveDownCommand { get; }

    private bool enabled;
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value)
            {
                return;
            }
            if (owner.TrySetEnabled(this, value))
            {
                SetProperty(ref enabled, value);
            }
            else
            {
                // Refused (it's the last widget on): tell the checkbox to show the old value again.
                OnPropertyChanged();
            }
        }
    }

    internal void SyncEnabled(bool value) => SetProperty(ref enabled, value, nameof(Enabled));
}

/// <summary>
/// Backs the settings window. It edits the LIVE settings object and calls
/// <c>apply</c> after every change, so the island updates instantly and App
/// saves the file — there's no Save button.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private static readonly Dictionary<string, string> WidgetNames = new()
    {
        [WidgetIds.Clock] = "General (clock & apps)",
        [WidgetIds.Media] = "Now playing",
        [WidgetIds.Timer] = "Focus timer",
        [WidgetIds.Notes] = "Notes",
        [WidgetIds.Clipboard] = "Clipboard",
        [WidgetIds.Volume] = "Volume",
        [WidgetIds.Shelf] = "File Drop Shelf",
        [WidgetIds.Launcher] = "Launcher",
        [WidgetIds.Inbox] = "Inbox",
        [WidgetIds.AiLimits] = "AI Limits",
    };

    private readonly AppSettings settings;
    private readonly IStartupRegistration startup;
    private readonly Action<AppSettings> apply;
    private readonly IAiStatusLineController? statusLineController;
    private readonly Action<string>? onStatusLineConnected;
    private readonly Action? onShowWelcome;
    private readonly IAppUpdateService? updateService;
    private readonly ILicenseStatusProvider? licenseProvider;

    public SettingsViewModel(
        AppSettings settings,
        IStartupRegistration startup,
        IReadOnlyList<MonitorInfo> monitors,
        Action<AppSettings> apply,
        IAiStatusLineController? statusLineController = null,
        Action<string>? onStatusLineConnected = null,
        Action? onShowWelcome = null,
        IAppUpdateService? updateService = null,
        IReadOnlyDictionary<string, string>? extraWidgetNames = null,
        ILicenseStatusProvider? licenseProvider = null)
    {
        this.settings = settings;
        this.startup = startup;
        this.apply = apply;
        this.statusLineController = statusLineController;
        this.onStatusLineConnected = onStatusLineConnected;
        this.onShowWelcome = onShowWelcome;
        this.updateService = updateService;
        this.licenseProvider = licenseProvider;
        if (this.updateService is not null)
        {
            this.updateService.PropertyChanged += OnUpdateServicePropertyChanged;
        }

        backgroundHex = settings.BackgroundColor;
        textHex = settings.TextColor ?? "";

        Monitors = new ObservableCollection<MonitorOption>(BuildMonitorOptions(monitors));
        selectedMonitor = FindMonitorOption(Monitors, settings.MonitorDeviceName);

        Widgets = new ObservableCollection<WidgetRowViewModel>(settings.Widgets.Select(w =>
            new WidgetRowViewModel(this, w.Id, ResolveWidgetDisplayName(w.Id, extraWidgetNames), w.Enabled)));

        WorldClocks = new ObservableCollection<string>(settings.WorldClockTimeZoneIds);

        UsePresetCommand = new RelayCommand<ColorPreset>(UsePreset);
        AddClockCommand = new RelayCommand(AddClock);
        RemoveClockCommand = new RelayCommand<string>(RemoveClock);
        ShowWelcomeCommand = new RelayCommand(() => this.onShowWelcome?.Invoke());
        CheckUpdatesCommand = new AsyncRelayCommand(async () =>
        {
            if (this.updateService is not null)
            {
                await this.updateService.CheckAndDownloadAsync();
            }
        });
        RestartToUpdateCommand = new RelayCommand(() => this.updateService?.ApplyAndRestart());
        ManageLicenseCommand = new RelayCommand(() => this.licenseProvider?.ManageLicenseAction?.Invoke());
    }

    private static string ResolveWidgetDisplayName(string id, IReadOnlyDictionary<string, string>? extraWidgetNames) =>
        WidgetNames.TryGetValue(id, out var builtIn) ? builtIn
        : extraWidgetNames is not null && extraWidgetNames.TryGetValue(id, out var custom) ? custom
        : id;

    public void Detach()
    {
        if (updateService is not null)
        {
            updateService.PropertyChanged -= OnUpdateServicePropertyChanged;
        }
    }

    private void OnUpdateServicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(CanCheckForUpdates));
        OnPropertyChanged(nameof(IsUpdateReady));
        OnPropertyChanged(nameof(ShowCheckUpdatesButton));
    }

    // ---------- Navigation ----------

    private SettingsSection selectedSection = SettingsSection.General;
    public SettingsSection SelectedSection
    {
        get => selectedSection;
        set
        {
            if (SetProperty(ref selectedSection, value))
            {
                OnPropertyChanged(nameof(IsGeneralSection));
                OnPropertyChanged(nameof(IsAppearanceSection));
                OnPropertyChanged(nameof(IsWidgetsSection));
                OnPropertyChanged(nameof(IsTimersSection));
            }
        }
    }

    public bool IsGeneralSection => SelectedSection == SettingsSection.General;
    public bool IsAppearanceSection => SelectedSection == SettingsSection.Appearance;
    public bool IsWidgetsSection => SelectedSection == SettingsSection.Widgets;
    public bool IsTimersSection => SelectedSection == SettingsSection.Timers;

    // ---------- Appearance ----------

    public IslandShape Shape
    {
        get => settings.Shape;
        set => Change(settings.Shape != value, () =>
        {
            settings.Shape = value;
            if (value == IslandShape.Notch)
            {
                settings.FloatingCenterXDip = null;
                settings.FloatingTopDip = null;
            }
        });
    }

    public IReadOnlyList<ColorPreset> Presets => ThemeColors.Presets;
    public IRelayCommand<ColorPreset> UsePresetCommand { get; }

    private string backgroundHex;
    /// <summary>What's typed in the box. Only valid colours reach the settings.</summary>
    public string BackgroundHex
    {
        get => backgroundHex;
        set
        {
            var normalized = NormalizeHexInput(value);
            var changed = SetProperty(ref backgroundHex, normalized);
            if (!changed && !string.Equals(value, normalized, StringComparison.Ordinal))
            {
                OnPropertyChanged();
            }

            if (ThemeColors.TryParseUsable(normalized, out _))
            {
                ColorError = null;
                Change(true, () => settings.BackgroundColor = normalized.Trim());
            }
            else
            {
                ColorError = ThemeColors.TryParse(normalized, out _) ? TooTransparent : "Use a colour like #1E3A2F";
            }
        }
    }

    private string textHex;
    /// <summary>Empty = automatic (white or near-black to suit the background).</summary>
    public string TextHex
    {
        get => textHex;
        set
        {
            var normalized = NormalizeHexInput(value);
            var changed = SetProperty(ref textHex, normalized);
            if (!changed && !string.Equals(value, normalized, StringComparison.Ordinal))
            {
                OnPropertyChanged();
            }

            if (string.IsNullOrWhiteSpace(normalized))
            {
                ColorError = null;
                Change(true, () => settings.TextColor = null);
            }
            else if (ThemeColors.TryParseUsable(normalized, out _))
            {
                ColorError = null;
                Change(true, () => settings.TextColor = normalized.Trim());
            }
            else
            {
                ColorError = ThemeColors.TryParse(normalized, out _)
                    ? TooTransparent
                    : "Use a colour like #FFFFFF, or leave text empty for automatic";
            }
        }
    }

    private static string NormalizeHexInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return "";
        }

        // Collapse repeated leading '#' (e.g. double-clicking digits after '#' then typing "#12").
        var trimmedStart = raw.TrimStart();
        if (trimmedStart.StartsWith("##", StringComparison.Ordinal))
        {
            var rest = trimmedStart.TrimStart('#');
            return "#" + rest;
        }

        return raw;
    }

    private const string TooTransparent = "That colour is mostly transparent: the island would be invisible";

    private string? colorError;
    public string? ColorError { get => colorError; private set => SetProperty(ref colorError, value); }

    // ---------- Display ----------

    private bool syncingFromSettings;

    public ObservableCollection<MonitorOption> Monitors { get; }

    private MonitorOption selectedMonitor;
    public MonitorOption SelectedMonitor
    {
        get => selectedMonitor;
        set
        {
            if (value is not null && SetProperty(ref selectedMonitor, value) && !syncingFromSettings)
            {
                Change(true, () =>
                {
                    settings.MonitorDeviceName = value.DeviceName;
                    settings.FloatingCenterXDip = null;
                    settings.FloatingTopDip = null;
                });
            }
        }
    }

    /// <summary>Refreshes Shape, monitor options/selection, and widget toggles after changes made from the island.</summary>
    public void SyncFromSettings(IReadOnlyList<MonitorInfo>? monitors = null)
    {
        syncingFromSettings = true;
        try
        {
            OnPropertyChanged(nameof(Shape));

            if (monitors is not null)
            {
                var nextOptions = BuildMonitorOptions(monitors);
                if (!Monitors.SequenceEqual(nextOptions))
                {
                    Monitors.Clear();
                    foreach (var option in nextOptions)
                    {
                        Monitors.Add(option);
                    }
                }
            }

            var match = FindMonitorOption(Monitors, settings.MonitorDeviceName);
            if (!Equals(selectedMonitor, match))
            {
                selectedMonitor = match;
                OnPropertyChanged(nameof(SelectedMonitor));
            }
            else if (monitors is not null)
            {
                // Re-assert selection in case the ComboBox cleared SelectedItem while Monitors rebuilt.
                OnPropertyChanged(nameof(SelectedMonitor));
            }

            foreach (var row in Widgets)
            {
                var setting = settings.Widgets.FirstOrDefault(w => w.Id == row.Id);
                if (setting is not null)
                {
                    row.SyncEnabled(setting.Enabled);
                }
            }
        }
        finally
        {
            syncingFromSettings = false;
        }
    }

    private static List<MonitorOption> BuildMonitorOptions(IReadOnlyList<MonitorInfo> monitors)
    {
        var options = new List<MonitorOption> { new(null, "Primary monitor") };
        foreach (var m in monitors)
        {
            var number = new string(m.DeviceName.Where(char.IsDigit).ToArray());
            options.Add(new MonitorOption(m.DeviceName, $"Display {number} ({m.BoundsPx.Width}×{m.BoundsPx.Height})"));
        }
        return options;
    }

    private static MonitorOption FindMonitorOption(IReadOnlyList<MonitorOption> options, string? deviceName) =>
        options.FirstOrDefault(o => string.Equals(o.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
        ?? options[0];

    // ---------- Widgets ----------

    public ObservableCollection<WidgetRowViewModel> Widgets { get; }

    internal bool TrySetEnabled(WidgetRowViewModel row, bool enabled)
    {
        var setting = settings.Widgets.First(w => w.Id == row.Id);
        if (!enabled && settings.Widgets.Count(w => w.Enabled) <= 1)
        {
            return false; // the island always shows at least one widget
        }
        Change(true, () => setting.Enabled = enabled);
        return true;
    }

    internal void Move(WidgetRowViewModel row, int delta)
    {
        var from = Widgets.IndexOf(row);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= Widgets.Count)
        {
            return;
        }

        Widgets.Move(from, to);
        var setting = settings.Widgets[from];
        settings.Widgets.RemoveAt(from);
        settings.Widgets.Insert(to, setting);
        Change(true, () => { });
    }

    // ---------- Behaviour ----------

    /// <summary>Read from and written to the registry directly (not settings.json).</summary>
    public bool StartWithWindows
    {
        get => startup.IsEnabled;
        set
        {
            startup.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    public bool HideInFullScreen
    {
        get => settings.HideInFullScreen;
        set => Change(settings.HideInFullScreen != value, () => settings.HideInFullScreen = value);
    }

    public bool HoverToShow
    {
        get => settings.HoverToShow;
        set => Change(settings.HoverToShow != value, () => settings.HoverToShow = value);
    }

    /// <summary>0 = off, up to 60 seconds.</summary>
    public int HideAgainSeconds
    {
        get => settings.HideAgainSeconds;
        set
        {
            var v = Math.Clamp(value, 0, 60);
            Change(settings.HideAgainSeconds != v, () => settings.HideAgainSeconds = v);
        }
    }

    public bool AlertSound
    {
        get => settings.AlertSound;
        set => Change(settings.AlertSound != value, () => settings.AlertSound = value);
    }

    // ---------- Focus timer ----------

    public int WorkMinutes
    {
        get => settings.Timer.WorkMinutes;
        set => SetMinutes(value, 180, v => settings.Timer.WorkMinutes = v, settings.Timer.WorkMinutes);
    }

    public int ShortBreakMinutes
    {
        get => settings.Timer.ShortBreakMinutes;
        set => SetMinutes(value, 180, v => settings.Timer.ShortBreakMinutes = v, settings.Timer.ShortBreakMinutes);
    }

    public int LongBreakMinutes
    {
        get => settings.Timer.LongBreakMinutes;
        set => SetMinutes(value, 180, v => settings.Timer.LongBreakMinutes = v, settings.Timer.LongBreakMinutes);
    }

    public int RoundsBeforeLongBreak
    {
        get => settings.Timer.RoundsBeforeLongBreak;
        set => SetMinutes(value, 12, v => settings.Timer.RoundsBeforeLongBreak = v, settings.Timer.RoundsBeforeLongBreak);
    }

    // ---------- AI ----------

    /// <summary>
    /// Pill, peek and chime when an AI session needs you. Sessions are always listed in
    /// General; this only controls the interruptions. Unset means on (see SettingsService).
    /// </summary>
    public bool AiSessionAlerts
    {
        get => settings.AiSessionAlerts ?? true;
        set => Change(AiSessionAlerts != value, () => settings.AiSessionAlerts = value);
    }

    /// <summary>
    /// Show Approve / Deny buttons on the island for Claude Desktop permission requests.
    /// Unset means on (see SettingsService).
    /// </summary>
    public bool ApproveFromIsland
    {
        get => settings.ApproveFromIsland ?? true;
        set => Change(ApproveFromIsland != value, () => settings.ApproveFromIsland = value);
    }

    public bool AiLimitPeeksEnabled
    {
        get => settings.AiLimits.LimitPeeksEnabled;
        set => Change(settings.AiLimits.LimitPeeksEnabled != value, () => settings.AiLimits.LimitPeeksEnabled = value);
    }

    public bool AiShowRemainingPercent
    {
        get => settings.AiLimits.ShowRemainingPercent;
        set => Change(settings.AiLimits.ShowRemainingPercent != value, () => settings.AiLimits.ShowRemainingPercent = value);
    }

    public bool AiBackgroundProbeEnabled
    {
        get => settings.AiLimits.BackgroundProbeEnabled;
        set => Change(settings.AiLimits.BackgroundProbeEnabled != value, () => settings.AiLimits.BackgroundProbeEnabled = value);
    }

    public IRelayCommand ShowWelcomeCommand { get; }
    public IAsyncRelayCommand CheckUpdatesCommand { get; }
    public IRelayCommand RestartToUpdateCommand { get; }
    public IRelayCommand ManageLicenseCommand { get; }

    public string AppVersionText => $"v{updateService?.CurrentVersion ?? "1.0.0"}";
    public string UpdateStatusText => updateService?.StatusText ?? "Portable / dev build";
    public bool CanCheckForUpdates => updateService is { IsUpdateSupported: true } && updateService.State is not (UpdateState.Checking or UpdateState.Downloading or UpdateState.UpdateReady);
    public bool IsUpdateReady => updateService?.State == UpdateState.UpdateReady;
    public bool ShowCheckUpdatesButton => updateService is { IsUpdateSupported: true } && !IsUpdateReady;

    public bool HasLicenseSection => licenseProvider is not null;
    public string LicensePlanName => licenseProvider?.PlanDisplayName ?? "";
    public string LicenseStatusSummary => licenseProvider?.StatusSummary ?? "";
    public bool HasManageLicenseAction => licenseProvider?.ManageLicenseAction is not null;

    private string? statusLineError;
    public string? StatusLineError { get => statusLineError; private set => SetProperty(ref statusLineError, value); }

    public bool IsClaudeCliInstalled => statusLineController?.IsCliInstalled("claude") ?? false;

    public bool IsAntigravityCliInstalled => statusLineController?.IsCliInstalled("antigravity") ?? false;

    public string ClaudeStatusLineHint => IsClaudeCliInstalled
        ? "Adds Isla's statusLine command to ~/.claude/settings.json (.bak saved first) for live 5h & weekly limits."
        : "Install Claude Code CLI (claude) to enable live 5h & weekly limits.";

    public string AntigravityStatusLineHint => IsAntigravityCliInstalled
        ? "Adds Isla's statusLine command to ~/.gemini/antigravity-cli/settings.json (.bak saved first) for live quota."
        : "Install agy CLI (Antigravity CLI) to enable live quota.";

    public bool ClaudeStatusLineConnected
    {
        get => IsClaudeCliInstalled && (statusLineController?.IsConnected("claude") ?? false);
        set => SetStatusLineConnected("claude", value, nameof(ClaudeStatusLineConnected));
    }

    public bool AntigravityStatusLineConnected
    {
        get => IsAntigravityCliInstalled && (statusLineController?.IsConnected("antigravity") ?? false);
        set => SetStatusLineConnected("antigravity", value, nameof(AntigravityStatusLineConnected));
    }

    private void SetStatusLineConnected(string providerId, bool connect, string propertyName)
    {
        if (statusLineController is null || !statusLineController.IsCliInstalled(providerId))
        {
            OnPropertyChanged(propertyName);
            return;
        }

        var current = statusLineController.IsConnected(providerId);
        if (current == connect)
        {
            return;
        }

        var ok = connect
            ? statusLineController.Connect(providerId, out var error)
            : statusLineController.Disconnect(providerId, out error);

        if (ok)
        {
            if (string.Equals(providerId, "claude", StringComparison.OrdinalIgnoreCase))
            {
                settings.AiLimits.ClaudeStatusLineUserDisabled = !connect;
            }
            else if (string.Equals(providerId, "antigravity", StringComparison.OrdinalIgnoreCase))
            {
                settings.AiLimits.AntigravityStatusLineUserDisabled = !connect;
            }

            StatusLineError = null;
            OnPropertyChanged(propertyName);
            apply(settings);
            if (connect)
            {
                onStatusLineConnected?.Invoke(providerId);
            }
        }
        else
        {
            StatusLineError = error ?? "Failed to update statusLine configuration.";
            OnPropertyChanged(propertyName);
        }
    }

    // ---------- World clocks ----------

    public ObservableCollection<string> WorldClocks { get; }

    private string newClockId = "";
    public string NewClockId { get => newClockId; set => SetProperty(ref newClockId, value ?? ""); }

    private string? clockError;
    public string? ClockError { get => clockError; private set => SetProperty(ref clockError, value); }

    public IRelayCommand AddClockCommand { get; }
    public IRelayCommand<string> RemoveClockCommand { get; }

    // ---------- helpers ----------

    /// <summary>Applies one change: writes it, raises PropertyChanged for the caller, then apply().</summary>
    private void Change(bool changed, Action write, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (!changed)
        {
            return;
        }
        write();
        if (property is not null && property != nameof(BackgroundHex) && property != nameof(TextHex))
        {
            OnPropertyChanged(property);
        }
        apply(settings);
    }

    private void SetMinutes(int value, int max, Action<int> write, int current,
        [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        var v = Math.Clamp(value, 1, max);
        Change(v != current, () => write(v), property);
        if (v != value)
        {
            OnPropertyChanged(property); // show the clamped number in the box
        }
    }

    private void UsePreset(ColorPreset? preset)
    {
        if (preset is null)
        {
            return;
        }
        // Set both, then apply once.
        settings.BackgroundColor = preset.Background;
        settings.TextColor = preset.Text;
        backgroundHex = preset.Background;
        textHex = preset.Text;
        ColorError = null;
        OnPropertyChanged(nameof(BackgroundHex));
        OnPropertyChanged(nameof(TextHex));
        apply(settings);
    }

    private void AddClock()
    {
        var id = NewClockId.Trim();
        if (id.Length == 0)
        {
            return;
        }
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            ClockError = "Unknown time zone. Try names like Asia/Tokyo or Europe/London";
            return;
        }

        ClockError = null;
        NewClockId = "";
        if (WorldClocks.Contains(id))
        {
            return;
        }
        WorldClocks.Add(id);
        settings.WorldClockTimeZoneIds.Add(id);
        apply(settings);
    }

    private void RemoveClock(string? id)
    {
        if (id is not null && WorldClocks.Remove(id))
        {
            settings.WorldClockTimeZoneIds.Remove(id);
            apply(settings);
        }
    }
}
