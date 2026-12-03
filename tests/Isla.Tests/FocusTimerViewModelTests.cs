using Isla.Audio;
using Isla.Settings;
using Isla.Widgets.ClockBattery;
using Isla.Widgets.Timer;

namespace Isla.Tests;

public class FocusTimerViewModelTests
{
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    // Records what the timer asked the speakers to do.
    private sealed class FakeSound : ISoundPlayer
    {
        public List<string> Calls { get; } = [];
        public void PlayChime() => Calls.Add("chime");
        public void SetNoise(NoiseKind kind) => Calls.Add($"noise:{kind}");
    }

    private readonly FakeClock clock = new(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.FromHours(8)));
    private readonly FakeSound sound = new();
    private bool alertsOn = true;
    private int peeks;

    private FocusTimerViewModel Make()
    {
        var vm = new FocusTimerViewModel(clock, sound, new TimerSettings(), () => alertsOn);
        vm.PeekRequested += (_, _) => peeks++;
        return vm;
    }

    private void Advance(FocusTimerViewModel vm, TimeSpan by)
    {
        clock.Now += by;
        vm.Tick();
    }

    [Fact]
    public void Starts_idle_and_inactive()
    {
        var vm = Make();

        Assert.Equal(TimerPhase.Idle, vm.Phase);
        Assert.False(vm.IsActive);
        Assert.Equal("25:00", vm.RemainingText);
        Assert.Equal(Isla.Widgets.WidgetPriority.Timer, vm.Priority);
    }

    [Fact]
    public void Start_pomodoro_runs_work_and_takes_the_pill()
    {
        var vm = Make();

        vm.StartCommand.Execute(null);

        Assert.Equal(TimerPhase.Work, vm.Phase);
        Assert.True(vm.IsActive);
        Assert.Equal("Focus 25:00", vm.CollapsedText);
        Assert.Equal("Focus · round 1", vm.PhaseText);
    }

    [Fact]
    public void Tick_counts_down_from_end_time()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);

        Advance(vm, TimeSpan.FromSeconds(90));

        Assert.Equal("23:30", vm.RemainingText);
        Assert.Equal(0.06, vm.Progress, 3);
    }

    [Fact]
    public void Pause_keeps_remaining_and_releases_the_pill()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);
        Advance(vm, TimeSpan.FromSeconds(60));

        vm.PauseCommand.Execute(null);
        Advance(vm, TimeSpan.FromMinutes(10));

        Assert.Equal("24:00", vm.RemainingText);
        Assert.False(vm.IsActive);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public void Resume_continues_from_paused_remaining()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);
        Advance(vm, TimeSpan.FromSeconds(60));
        vm.PauseCommand.Execute(null);
        Advance(vm, TimeSpan.FromMinutes(10));

        vm.StartCommand.Execute(null);
        Advance(vm, TimeSpan.FromSeconds(30));

        Assert.Equal("23:30", vm.RemainingText);
    }

    [Fact]
    public void Work_end_chimes_peeks_and_auto_starts_short_break()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);

        Advance(vm, TimeSpan.FromMinutes(25));

        Assert.Equal(["chime"], sound.Calls);
        Assert.Equal(1, peeks);
        Assert.Equal(TimerPhase.ShortBreak, vm.Phase);
        Assert.True(vm.IsRunning);
        Assert.Equal("5:00", vm.RemainingText);
        Assert.Equal("Break 5:00", vm.CollapsedText);
    }

    [Fact]
    public void Break_end_waits_for_start_of_next_round()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);
        Advance(vm, TimeSpan.FromMinutes(25));

        Advance(vm, TimeSpan.FromMinutes(5));

        Assert.Equal(TimerPhase.Work, vm.Phase);
        Assert.Equal(2, vm.Round);
        Assert.False(vm.IsRunning);
        Assert.Equal("25:00", vm.RemainingText);
        Assert.Equal(2, peeks);
    }

    [Fact]
    public void Fourth_round_is_followed_by_long_break()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);
        for (var i = 0; i < 3; i++)
        {
            vm.SkipCommand.Execute(null); // work → break
            vm.SkipCommand.Execute(null); // break → next work (waiting)
            vm.StartCommand.Execute(null);
        }

        vm.SkipCommand.Execute(null); // end of round 4

        Assert.Equal(TimerPhase.LongBreak, vm.Phase);
        Assert.Equal("15:00", vm.RemainingText);
    }

    [Fact]
    public void Long_gap_finishes_phase_once()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);

        Advance(vm, TimeSpan.FromHours(3)); // PC slept

        Assert.Equal(["chime"], sound.Calls);
        Assert.Equal(TimerPhase.ShortBreak, vm.Phase);
        Assert.Equal("5:00", vm.RemainingText); // break counts from wake-up
    }

    // Review fix: setting the PC clock back mid-session must not show 85:00 or a negative bar.
    [Fact]
    public void Clock_set_backwards_keeps_remaining_and_progress_in_range()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);

        clock.Now -= TimeSpan.FromHours(1);
        vm.Tick();

        Assert.Equal("25:00", vm.RemainingText);
        Assert.Equal(0, vm.Progress, 3);
    }

    [Fact]
    public void Countdown_mode_runs_chosen_minutes_then_done()
    {
        var vm = Make();
        vm.Mode = TimerMode.Countdown;
        vm.CountdownMinutes = 10;

        vm.StartCommand.Execute(null);
        Assert.Equal("10:00", vm.RemainingText);
        Assert.Equal("Timer 10:00", vm.CollapsedText);

        Advance(vm, TimeSpan.FromMinutes(10));

        Assert.Equal(TimerPhase.Done, vm.Phase);
        Assert.Equal(["chime"], sound.Calls);
        Assert.False(vm.IsActive);
        Assert.Equal("Time's up", vm.PhaseText);
    }

    [Fact]
    public void Alert_sound_off_still_peeks_but_no_chime()
    {
        alertsOn = false;
        var vm = Make();
        vm.StartCommand.Execute(null);

        Advance(vm, TimeSpan.FromMinutes(25));

        Assert.DoesNotContain("chime", sound.Calls);
        Assert.Equal(1, peeks);
    }

    [Fact]
    public void Reset_returns_to_idle_and_stops_noise()
    {
        var vm = Make();
        vm.Noise = NoiseKind.White;
        vm.StartCommand.Execute(null);
        vm.SkipCommand.Execute(null);
        vm.SkipCommand.Execute(null); // round 2 waiting

        vm.StartCommand.Execute(null);
        vm.ResetCommand.Execute(null);

        Assert.Equal("noise:Off", sound.Calls[^1]);
        Assert.Equal(TimerPhase.Idle, vm.Phase);
        Assert.Equal(1, vm.Round);
        Assert.Equal("25:00", vm.RemainingText);
    }

    [Fact]
    public void Noise_plays_only_while_running()
    {
        var vm = Make();

        vm.Noise = NoiseKind.White;
        Assert.Empty(sound.Calls);

        vm.StartCommand.Execute(null);
        Assert.Equal(["noise:White"], sound.Calls);

        vm.Noise = NoiseKind.Brown;
        vm.PauseCommand.Execute(null);
        Assert.Equal(["noise:White", "noise:Brown", "noise:Off"], sound.Calls);
    }

    [Fact]
    public void Skip_ends_current_phase_without_chime()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);

        vm.SkipCommand.Execute(null);

        Assert.Equal(TimerPhase.ShortBreak, vm.Phase);
        Assert.True(vm.IsRunning);
        Assert.DoesNotContain("chime", sound.Calls);
        Assert.Equal(0, peeks);
    }

    [Fact]
    public void Skip_while_paused_enters_next_phase_paused()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);
        vm.PauseCommand.Execute(null);
        Assert.False(vm.IsRunning);

        vm.SkipCommand.Execute(null);

        Assert.Equal(TimerPhase.ShortBreak, vm.Phase);
        Assert.False(vm.IsRunning);
        Assert.False(vm.IsActive);
        Assert.Equal("5:00", vm.RemainingText);
        Assert.DoesNotContain("chime", sound.Calls);
    }

    [Fact]
    public void Changing_mode_resets_to_idle()
    {
        var vm = Make();
        vm.StartCommand.Execute(null);

        vm.Mode = TimerMode.Countdown;

        Assert.Equal(TimerPhase.Idle, vm.Phase);
        Assert.False(vm.IsRunning);
        Assert.Equal("25:00", vm.RemainingText); // default countdown is 25 min
    }

    [Fact]
    public void Changing_countdown_preset_while_running_restarts_at_new_length()
    {
        var vm = Make();
        vm.Mode = TimerMode.Countdown;
        vm.CountdownMinutes = 5;
        vm.StartCommand.Execute(null);
        Advance(vm, TimeSpan.FromMinutes(1));
        Assert.Equal("4:00", vm.RemainingText);

        vm.CountdownMinutes = 60;

        Assert.Equal(TimerPhase.Countdown, vm.Phase);
        Assert.True(vm.IsRunning);
        Assert.True(vm.IsActive);
        Assert.Equal("1:00:00", vm.RemainingText);
        Assert.Equal("Timer 1:00:00", vm.CollapsedText);
        Assert.Equal(0, vm.Progress, 3);
    }

    [Fact]
    public void Changing_countdown_preset_while_paused_or_done_resets_to_new_length()
    {
        var vm = Make();
        vm.Mode = TimerMode.Countdown;
        vm.CountdownMinutes = 5;
        vm.StartCommand.Execute(null);
        Advance(vm, TimeSpan.FromMinutes(1));
        vm.PauseCommand.Execute(null);

        vm.CountdownMinutes = 15;
        Assert.Equal(TimerPhase.Idle, vm.Phase);
        Assert.False(vm.IsRunning);
        Assert.Equal("15:00", vm.RemainingText);

        vm.StartCommand.Execute(null);
        Advance(vm, TimeSpan.FromMinutes(15));
        Assert.Equal(TimerPhase.Done, vm.Phase);

        vm.CountdownMinutes = 10;
        Assert.Equal(TimerPhase.Idle, vm.Phase);
        Assert.Equal("10:00", vm.RemainingText);
    }

    [Fact]
    public void RefreshSettings_updates_idle_timer_without_touching_running_or_paused_timer()
    {
        var timerSettings = new TimerSettings { WorkMinutes = 25 };
        var vm = new FocusTimerViewModel(clock, sound, timerSettings, () => alertsOn);
        Assert.Equal("25:00", vm.RemainingText);

        timerSettings.WorkMinutes = 1;
        vm.RefreshSettings();
        Assert.Equal(TimerPhase.Idle, vm.Phase);
        Assert.Equal("1:00", vm.RemainingText);

        // Running timer must not be reset.
        vm.StartCommand.Execute(null);
        Advance(vm, TimeSpan.FromSeconds(10));
        timerSettings.WorkMinutes = 15;
        vm.RefreshSettings();
        Assert.Equal(TimerPhase.Work, vm.Phase);
        Assert.True(vm.IsRunning);
        Assert.Equal("0:50", vm.RemainingText);

        // Paused timer must not be reset either.
        vm.PauseCommand.Execute(null);
        timerSettings.WorkMinutes = 40;
        vm.RefreshSettings();
        Assert.Equal(TimerPhase.Work, vm.Phase);
        Assert.False(vm.IsRunning);
        Assert.Equal("0:50", vm.RemainingText);
    }
}
