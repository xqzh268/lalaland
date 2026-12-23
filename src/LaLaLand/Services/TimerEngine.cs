namespace LaLaLand.Services;

public enum TimerPhase { Idle, Countdown, Focus, ShortBreak, LongBreak }

public sealed record PomodoroPlan(int FocusMinutes = 25, int ShortBreakMinutes = 5, int LongBreakMinutes = 15, int Rounds = 4, bool AutoContinue = false);

/// <param name="EndsAt">Set while running; wall-clock time, so sleep and restarts do not stretch the timer.</param>
/// <param name="Remaining">Time left while paused.</param>
/// <param name="CompletedFocus">Focus phases finished in the current pomodoro cycle.</param>
public sealed record TimerState(TimerPhase Phase, DateTimeOffset? EndsAt, TimeSpan Remaining, TimeSpan Total, int CompletedFocus)
{
    public static readonly TimerState Idle = new(TimerPhase.Idle, null, TimeSpan.Zero, TimeSpan.Zero, 0);
}

/// <param name="Next">The phase that follows (running or waiting to be started); Idle when everything is done.</param>
public sealed record TimerCompletion(TimerPhase Finished, TimerPhase Next, bool NextIsRunning, DateTimeOffset EndedAt);

/// <summary>Countdown and pomodoro rules without any UI or real timers. Single threaded.</summary>
public sealed class TimerEngine(Func<DateTimeOffset> now)
{
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(24);

    public TimerState State { get; private set; } = TimerState.Idle;

    public bool IsActive => State.Phase != TimerPhase.Idle;
    public bool IsRunning => State.EndsAt is not null;
    public bool IsPomodoro => State.Phase is TimerPhase.Focus or TimerPhase.ShortBreak or TimerPhase.LongBreak;
    /// <summary>A pomodoro phase that has been prepared but not started yet.</summary>
    public bool IsWaiting => IsPomodoro && !IsRunning && State.Remaining == State.Total;

    public TimeSpan Remaining => State.EndsAt is { } end ? Max(end - now(), TimeSpan.Zero) : State.Remaining;

    /// <summary>Share of the time that is left, 1 → 0.</summary>
    public double Fraction => State.Total > TimeSpan.Zero ? Math.Clamp(Remaining / State.Total, 0, 1) : 0;

    public void StartCountdown(TimeSpan duration) => Begin(TimerPhase.Countdown, Limit(duration), 0, run: true);

    public void StartPomodoro(PomodoroPlan plan) => Begin(TimerPhase.Focus, Length(TimerPhase.Focus, plan), 0, run: true);

    public void Pause()
    {
        if (IsRunning)
            State = State with { EndsAt = null, Remaining = Remaining };
    }

    public void Resume()
    {
        if (IsActive && !IsRunning)
            State = State with { EndsAt = now() + State.Remaining, Remaining = TimeSpan.Zero };
    }

    /// <summary>Lengthens the current phase.</summary>
    public void Add(TimeSpan extra)
    {
        if (!IsActive || extra <= TimeSpan.Zero)
            return;
        extra = Min(extra, MaxDuration - Remaining);
        State = State with
        {
            EndsAt = State.EndsAt + extra,
            Remaining = IsRunning ? TimeSpan.Zero : State.Remaining + extra,
            Total = State.Total + extra,
        };
    }

    public void Stop() => State = TimerState.Idle;

    /// <summary>Ends the current pomodoro phase early and starts the next one. A skipped focus phase does not count.</summary>
    public void Skip(PomodoroPlan plan)
    {
        if (!IsPomodoro)
            return;
        bool focus = State.Phase == TimerPhase.Focus;
        var next = focus ? TimerPhase.ShortBreak : TimerPhase.Focus;
        Begin(next, Length(next, plan), State.Phase == TimerPhase.LongBreak ? 0 : State.CompletedFocus, run: true);
    }

    /// <summary>Call when the time may be up; moves on and reports the finished phase once.</summary>
    public TimerCompletion? CheckElapsed(PomodoroPlan plan)
    {
        if (State.EndsAt is not { } end || now() < end)
            return null;
        var finished = State.Phase;
        if (finished == TimerPhase.Countdown)
        {
            Stop();
            return new(finished, TimerPhase.Idle, false, end);
        }
        int completed = finished switch
        {
            TimerPhase.Focus => State.CompletedFocus + 1,
            TimerPhase.LongBreak => 0,
            _ => State.CompletedFocus,
        };
        var next = finished != TimerPhase.Focus ? TimerPhase.Focus
            : completed >= Math.Max(1, plan.Rounds) ? TimerPhase.LongBreak : TimerPhase.ShortBreak;
        // The next phase counts from now: after a long sleep the user gets a full one, not a pile of missed ones.
        Begin(next, Length(next, plan), completed, plan.AutoContinue);
        return new(finished, next, plan.AutoContinue, end);
    }

    /// <summary>Takes over a saved state; anything implausible is ignored.</summary>
    public void Restore(TimerState? saved)
    {
        if (saved is null || !Enum.IsDefined(saved.Phase) || saved.Phase == TimerPhase.Idle ||
            saved.Total <= TimeSpan.Zero || saved.Total > MaxDuration || saved.CompletedFocus is < 0 or > 100)
            return;
        bool valid = saved.EndsAt is { } end
            ? end - now() <= saved.Total + TimeSpan.FromMinutes(1) // the clock may have been corrected slightly
            : saved.Remaining > TimeSpan.Zero && saved.Remaining <= saved.Total;
        if (valid)
            State = saved;
    }

    /// <summary>1:05:00 or 24:59. Rounds up, so a fresh 25 minutes reads 25:00 and zero means finished.</summary>
    public static string Format(TimeSpan time)
    {
        var t = TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, time.TotalSeconds) - 0.02));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    public static string Name(TimerPhase phase) => phase switch
    {
        TimerPhase.Focus => "专注",
        TimerPhase.ShortBreak => "休息",
        TimerPhase.LongBreak => "长休息",
        TimerPhase.Countdown => "计时",
        _ => "",
    };

    private void Begin(TimerPhase phase, TimeSpan length, int completed, bool run) =>
        State = new(phase, run ? now() + length : null, run ? TimeSpan.Zero : length, length, completed);

    private static TimeSpan Length(TimerPhase phase, PomodoroPlan plan) => Limit(TimeSpan.FromMinutes(phase switch
    {
        TimerPhase.ShortBreak => plan.ShortBreakMinutes,
        TimerPhase.LongBreak => plan.LongBreakMinutes,
        _ => plan.FocusMinutes,
    }));

    private static TimeSpan Limit(TimeSpan value) => Min(Max(value, TimeSpan.FromSeconds(1)), MaxDuration);
    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
