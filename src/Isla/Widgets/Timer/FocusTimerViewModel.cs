using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Audio;
using Isla.Settings;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.NowPlaying;

namespace Isla.Widgets.Timer;

/// <summary>
/// The Focus Timer: Pomodoro cycles (work → break → work...) or a single countdown.
/// <para>
/// It's a small state machine. <see cref="Phase"/> is the state; Start, Pause,
/// Reset, Skip and "time ran out" are the events that move between states.
/// </para>
/// <para>
/// Time is measured from an END TIME, not by counting ticks: if the PC sleeps or
/// a tick is late, the remaining time is still right, and a long gap ends the
/// phase exactly once.
/// </para>
/// </summary>
public sealed class FocusTimerViewModel : ObservableObject, IWidget, IPeekSource
{
    private readonly IClock clock;
    private readonly ISoundPlayer sound;
    private readonly TimerSettings settings;
    private readonly Func<bool> alertSoundOn;

    private DateTimeOffset endsAt;        // valid while running
    private TimeSpan remainingWhenPaused; // valid while not running
    private TimeSpan phaseLength;

    public FocusTimerViewModel(IClock clock, ISoundPlayer sound, TimerSettings settings, Func<bool> alertSoundOn)
    {
        this.clock = clock;
        this.sound = sound;
        this.settings = settings;
        this.alertSoundOn = alertSoundOn;

        StartCommand = new RelayCommand(Start);
        PauseCommand = new RelayCommand(Pause);
        ResetCommand = new RelayCommand(Reset);
        SkipCommand = new RelayCommand(() => FinishPhase(alert: false));

        Reset();
    }

    public string Id => "timer";
    public string Title => "Focus";
    public int Priority => WidgetPriority.Timer;

    public event EventHandler? PeekRequested;

    public IRelayCommand StartCommand { get; }
    public IRelayCommand PauseCommand { get; }
    public IRelayCommand ResetCommand { get; }
    public IRelayCommand SkipCommand { get; }

    public IReadOnlyList<int> CountdownPresets { get; } = [5, 10, 15, 25, 45, 60];

    private bool isActive;
    /// <summary>Owns the collapsed pill only while running (like playing music).</summary>
    public bool IsActive { get => isActive; private set => SetProperty(ref isActive, value); }

    private bool isRunning;
    public bool IsRunning { get => isRunning; private set => SetProperty(ref isRunning, value); }

    private TimerMode mode = TimerMode.Pomodoro;
    /// <summary>Switching mode starts over.</summary>
    public TimerMode Mode
    {
        get => mode;
        set
        {
            if (SetProperty(ref mode, value))
            {
                Reset();
            }
        }
    }

    private int countdownMinutes = 25;
    public int CountdownMinutes
    {
        get => countdownMinutes;
        set
        {
            if (!SetProperty(ref countdownMinutes, Math.Clamp(value, 1, 180)) || Mode != TimerMode.Countdown)
            {
                return;
            }

            if (Phase == TimerPhase.Countdown && IsRunning)
            {
                EnterPhase(TimerPhase.Countdown, running: true); // restart at the newly picked preset
            }
            else
            {
                Reset(); // show the new length straight away
            }
        }
    }

    private NoiseKind noise;
    public NoiseKind Noise
    {
        get => noise;
        set
        {
            if (SetProperty(ref noise, value) && IsRunning)
            {
                sound.SetNoise(value); // switch colour mid-session
            }
        }
    }

    private TimerPhase phase;
    public TimerPhase Phase { get => phase; private set => SetProperty(ref phase, value); }

    private int round = 1;
    public int Round { get => round; private set => SetProperty(ref round, value); }

    private string remainingText = "";
    public string RemainingText { get => remainingText; private set => SetProperty(ref remainingText, value); }

    private double progress;
    /// <summary>0..1 of the current phase elapsed.</summary>
    public double Progress { get => progress; private set => SetProperty(ref progress, value); }

    private string phaseText = "";
    public string PhaseText { get => phaseText; private set => SetProperty(ref phaseText, value); }

    private string collapsedText = "";
    public string CollapsedText { get => collapsedText; private set => SetProperty(ref collapsedText, value); }

    /// <summary>Called every second while running.</summary>
    public void Tick()
    {
        if (IsRunning && clock.Now >= endsAt)
        {
            FinishPhase(alert: true);
        }
        UpdateTexts();
    }

    /// <summary>Updates the shown length when Timer settings change while idle.</summary>
    public void RefreshSettings()
    {
        if (Phase == TimerPhase.Idle)
        {
            Reset();
        }
    }

    private void Start()
    {
        if (IsRunning)
        {
            return;
        }

        if (Phase is TimerPhase.Idle or TimerPhase.Done)
        {
            EnterPhase(Mode == TimerMode.Pomodoro ? TimerPhase.Work : TimerPhase.Countdown, running: true);
            return;
        }

        // Resume (also starts a work round that was waiting after a break).
        endsAt = clock.Now + remainingWhenPaused;
        SetRunning(true);
        UpdateTexts();
    }

    private void Pause()
    {
        if (!IsRunning)
        {
            return;
        }
        remainingWhenPaused = Max(endsAt - clock.Now, TimeSpan.Zero);
        SetRunning(false);
        UpdateTexts();
    }

    private void Reset()
    {
        SetRunning(false);
        Round = 1;
        Phase = TimerPhase.Idle;
        phaseLength = Minutes(Mode == TimerMode.Pomodoro ? settings.WorkMinutes : CountdownMinutes);
        remainingWhenPaused = phaseLength;
        UpdateTexts();
    }

    /// <summary>The current phase is over (time ran out, or Skip). Moves to the next state.</summary>
    private void FinishPhase(bool alert)
    {
        if (Phase is TimerPhase.Idle or TimerPhase.Done)
        {
            return;
        }

        if (alert)
        {
            if (alertSoundOn())
            {
                sound.PlayChime();
            }
            PeekRequested?.Invoke(this, EventArgs.Empty);
        }

        var wasRunning = IsRunning;
        switch (Phase)
        {
            case TimerPhase.Work:
                // Breaks start on their own when running; skipping while paused keeps the break paused.
                var longBreak = Round % settings.RoundsBeforeLongBreak == 0;
                EnterPhase(longBreak ? TimerPhase.LongBreak : TimerPhase.ShortBreak, running: wasRunning);
                break;
            case TimerPhase.ShortBreak:
            case TimerPhase.LongBreak:
                // ...but the next work round waits until you're back and press Start.
                Round++;
                EnterPhase(TimerPhase.Work, running: false);
                break;
            case TimerPhase.Countdown:
                Phase = TimerPhase.Done;
                remainingWhenPaused = TimeSpan.Zero;
                SetRunning(false);
                UpdateTexts();
                break;
        }
    }

    private void EnterPhase(TimerPhase next, bool running)
    {
        Phase = next;
        phaseLength = Minutes(next switch
        {
            TimerPhase.Work => settings.WorkMinutes,
            TimerPhase.ShortBreak => settings.ShortBreakMinutes,
            TimerPhase.LongBreak => settings.LongBreakMinutes,
            _ => CountdownMinutes,
        });

        // Counted from NOW: after a long sleep the next phase gets its full length.
        endsAt = clock.Now + phaseLength;
        remainingWhenPaused = phaseLength;
        SetRunning(running);
        UpdateTexts();
    }

    /// <summary>Single place that starts/stops running, so noise always follows it.</summary>
    private void SetRunning(bool running)
    {
        if (IsRunning == running)
        {
            return;
        }
        IsRunning = running;
        IsActive = running;
        if (Noise != NoiseKind.Off)
        {
            sound.SetNoise(running ? Noise : NoiseKind.Off);
        }
    }

    private void UpdateTexts()
    {
        if (IsRunning && endsAt - clock.Now > phaseLength)
        {
            // The PC clock was set backwards: re-anchor so we never show more
            // time left than the phase has (and the bar never goes negative).
            endsAt = clock.Now + phaseLength;
        }

        var remaining = IsRunning ? Max(endsAt - clock.Now, TimeSpan.Zero) : remainingWhenPaused;
        var time = TimeFormat.Format(RoundUpToSecond(remaining));
        RemainingText = time;
        Progress = phaseLength > TimeSpan.Zero ? 1 - remaining.TotalSeconds / phaseLength.TotalSeconds : 0;

        PhaseText = Phase switch
        {
            TimerPhase.Work => $"Focus · round {Round}",
            TimerPhase.ShortBreak => "Short break",
            TimerPhase.LongBreak => "Long break",
            TimerPhase.Countdown => "Countdown",
            TimerPhase.Done => "Time's up",
            _ => "Ready",
        };

        CollapsedText = Phase switch
        {
            TimerPhase.Work => $"Focus {time}",
            TimerPhase.ShortBreak or TimerPhase.LongBreak => $"Break {time}",
            TimerPhase.Countdown => $"Timer {time}",
            _ => "",
        };
    }

    // 24:59.4 should read "25:00" for the first moment, like a real timer.
    private static TimeSpan RoundUpToSecond(TimeSpan t) =>
        TimeSpan.FromSeconds(Math.Ceiling(t.TotalSeconds - 0.001));

    private static TimeSpan Minutes(int m) => TimeSpan.FromMinutes(m);

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
