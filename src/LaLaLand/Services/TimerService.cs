using System.Text.Json;
using LaLaLand.Models;
using Microsoft.UI.Dispatching;

namespace LaLaLand.Services;

/// <summary>
/// Runs the <see cref="TimerEngine"/> for the whole app, so a timer also finishes on time while the panel is hidden,
/// and keeps it across restarts. It wakes up at the end of a phase, not every second.
/// </summary>
public sealed class TimerService : IDisposable
{
    // Dispatcher timers may stand still during sleep; looking at the clock now and then catches up after waking.
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    private readonly SettingsService _settings;
    private readonly DispatcherQueueTimer _wake;
    private readonly string _path = Path.Combine(SettingsService.DataDirectory, "timer.json");

    public TimerEngine Engine { get; } = new(() => DateTimeOffset.UtcNow);

    /// <summary>A phase ended; raised before <see cref="Changed"/>.</summary>
    public event Action<TimerCompletion>? Completed;
    public event Action? Changed;

    public TimerService(DispatcherQueue dispatcher, SettingsService settings)
    {
        _settings = settings;
        _wake = dispatcher.CreateTimer();
        _wake.IsRepeating = false;
        _wake.Tick += (_, _) => Check();
        settings.Changed += OnSettingsChanged;
    }

    public PomodoroPlan Plan
    {
        get
        {
            var s = _settings.Current;
            return new(s.PomodoroFocusMinutes, s.PomodoroShortBreakMinutes, s.PomodoroLongBreakMinutes, s.PomodoroRounds, s.PomodoroAutoContinue);
        }
    }

    /// <summary>Picks up the timer of the previous run; one that ended meanwhile is reported right away.</summary>
    public void Restore()
    {
        if (!_settings.Current.TimerEnabled)
            return;
        try
        {
            if (File.Exists(_path))
                Engine.Restore(JsonSerializer.Deserialize<TimerState>(File.ReadAllText(_path)));
        }
        catch (Exception ex)
        {
            Log.Error("Restoring the timer failed", ex);
        }
        if (!Engine.IsActive)
            return;
        Changed?.Invoke();
        Check();
    }

    public void StartCountdown(int minutes) => Apply(() => Engine.StartCountdown(TimeSpan.FromMinutes(minutes)));
    public void StartPomodoro() => Apply(() => Engine.StartPomodoro(Plan));
    public void Toggle() => Apply(() => { if (Engine.IsRunning) Engine.Pause(); else Engine.Resume(); });
    public void Add(int minutes) => Apply(() => Engine.Add(TimeSpan.FromMinutes(minutes)));
    public void Skip() => Apply(() => Engine.Skip(Plan));
    public void Stop() => Apply(Engine.Stop);

    private void Apply(Action action)
    {
        if (!_settings.Current.TimerEnabled && !Engine.IsActive)
            return;
        action();
        Save();
        Schedule();
        Changed?.Invoke();
    }

    private void Check()
    {
        if (Engine.CheckElapsed(Plan) is { } completion)
        {
            Save();
            Schedule();
            Completed?.Invoke(completion);
            Changed?.Invoke();
        }
        else
        {
            Schedule();
        }
    }

    private void Schedule()
    {
        _wake.Stop();
        if (!Engine.IsRunning)
            return;
        var wait = Engine.Remaining + TimeSpan.FromMilliseconds(5);
        _wake.Interval = wait < MaxWait ? wait : MaxWait;
        _wake.Start();
    }

    private void OnSettingsChanged(SettingsArea areas)
    {
        if (areas.HasFlag(SettingsArea.Modules) && !_settings.Current.TimerEnabled && Engine.IsActive)
            Stop();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(Engine.State));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving the timer failed", ex);
        }
    }

    public static string Describe(TimerCompletion done, PomodoroPlan plan)
    {
        string text = done.Finished switch
        {
            TimerPhase.Focus => done.Next == TimerPhase.LongBreak ? $"专注结束，长休息 {plan.LongBreakMinutes} 分钟" : $"专注结束，休息 {plan.ShortBreakMinutes} 分钟",
            TimerPhase.ShortBreak or TimerPhase.LongBreak => "休息结束，继续专注",
            _ => "计时结束",
        };
        var ended = done.EndedAt.ToLocalTime();
        return DateTimeOffset.UtcNow - done.EndedAt > TimeSpan.FromMinutes(1) ? $"{text}（{ended:H:mm} 已到时间）" : text;
    }

    public void Dispose()
    {
        _wake.Stop();
        _settings.Changed -= OnSettingsChanged;
    }
}
