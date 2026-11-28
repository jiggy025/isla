namespace Isla.Widgets.Timer;

public enum TimerMode
{
    /// <summary>Work / break cycles.</summary>
    Pomodoro,

    /// <summary>One plain countdown.</summary>
    Countdown,
}

/// <summary>Where the timer is in its cycle (the states of a small state machine).</summary>
public enum TimerPhase
{
    Idle,
    Work,
    ShortBreak,
    LongBreak,
    Countdown,
    Done,
}
