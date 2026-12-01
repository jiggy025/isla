using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Island;
using Isla.Settings;

namespace Isla.Onboarding;

/// <summary>
/// Backs the lightweight first-run welcome card so everyday non-technical Windows users
/// can pick their look and profile in seconds without ever seeing CLI jargon.
/// </summary>
public sealed class OnboardingViewModel : ObservableObject
{
    private readonly AppSettings settings;
    private readonly IStartupRegistration startup;
    private readonly Action<AppSettings> onPreview;
    private readonly Action<AppSettings> onCompleted;

    public OnboardingViewModel(
        AppSettings settings,
        IStartupRegistration startup,
        bool aiToolsDetected,
        Action<AppSettings> onPreview,
        Action<AppSettings> onCompleted)
    {
        this.settings = settings;
        this.startup = startup;
        this.onPreview = onPreview;
        this.onCompleted = onCompleted;

        includeAiTools = aiToolsDetected;
        AiToolsDetected = aiToolsDetected;

        UsePresetCommand = new RelayCommand<ColorPreset>(UsePreset);
        SelectEverydayCommand = new RelayCommand(() => IncludeAiTools = false);
        SelectAiToolsCommand = new RelayCommand(() => IncludeAiTools = true);
        FinishCommand = new RelayCommand(Finish);
    }

    public event EventHandler? Completed;

    public bool OnboardingCompleted => settings.OnboardingCompleted;
    public bool AiToolsDetected { get; }

    public IReadOnlyList<ColorPreset> Presets => ThemeColors.Presets;

    public IslandShape Shape
    {
        get => settings.Shape;
        set
        {
            if (settings.Shape == value)
            {
                return;
            }
            settings.Shape = value;
            if (value == IslandShape.Notch)
            {
                settings.FloatingCenterXDip = null;
                settings.FloatingTopDip = null;
            }
            OnPropertyChanged();
            onPreview(settings);
        }
    }

    private bool includeAiTools;
    public bool IncludeAiTools
    {
        get => includeAiTools;
        set
        {
            if (SetProperty(ref includeAiTools, value))
            {
                OnPropertyChanged(nameof(IsEverydaySelected));
            }
        }
    }

    public bool IsEverydaySelected => !IncludeAiTools;

    public bool StartWithWindows
    {
        get => startup.IsEnabled;
        set
        {
            startup.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    public string SelectedBackgroundHex => settings.BackgroundColor;

    public IRelayCommand<ColorPreset> UsePresetCommand { get; }
    public IRelayCommand SelectEverydayCommand { get; }
    public IRelayCommand SelectAiToolsCommand { get; }
    public IRelayCommand FinishCommand { get; }

    private void UsePreset(ColorPreset? preset)
    {
        if (preset is null)
        {
            return;
        }

        settings.BackgroundColor = preset.Background;
        settings.TextColor = preset.Text;
        OnPropertyChanged(nameof(SelectedBackgroundHex));
        onPreview(settings);
    }

    private void Finish()
    {
        foreach (var w in settings.Widgets)
        {
            if (w.Id is WidgetIds.AiLimits)
            {
                w.Enabled = IncludeAiTools;
            }
        }

        settings.AiSessionAlerts = IncludeAiTools;

        settings.OnboardingCompleted = true;
        OnPropertyChanged(nameof(OnboardingCompleted));
        onCompleted(settings);
        Completed?.Invoke(this, EventArgs.Empty);
    }
}
