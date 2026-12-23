using LaLaLand.Services;

namespace LaLaLand.Modules;

/// <summary>Countdown and pomodoro.</summary>
public sealed class TimerModule : IIslandModule
{
    private readonly TimerService _timer;
    private readonly SettingsService _settings;

    public TimerModule(TimerService timer, SettingsService settings)
    {
        _timer = timer;
        _settings = settings;
        timer.Changed += () => Changed?.Invoke();
    }

    public string Title => "计时器";
    public string Glyph => char.ConvertFromUtf32(0xE916);
    public bool Enabled => _settings.Current.TimerEnabled;
    public ModulePresence Presence => Enabled && _timer.Engine.IsActive ? ModulePresence.Ongoing : ModulePresence.None;
    public bool ShowRing => Presence == ModulePresence.Ongoing;
    public double? Progress => _timer.Engine.IsActive ? _timer.Engine.Fraction : null;
    public event Action? Changed;

    public string PillText
    {
        get
        {
            var e = _timer.Engine;
            string text = $"{TimerEngine.Name(e.State.Phase)} {TimerEngine.Format(e.Remaining)}";
            return e.IsWaiting ? text + " · 待开始" : e.IsRunning ? text : text + " · 已暂停";
        }
    }

    public TimeSpan? NextRefresh
    {
        get
        {
            if (!_timer.Engine.IsRunning)
                return null;
            double left = Math.Max(0, _timer.Engine.Remaining.TotalSeconds - 0.02); // see TimerEngine.Format
            return TimeSpan.FromSeconds(left % 1 + 0.01);
        }
    }

    public ModuleCard CreateCard() => new TimerCard(_timer);
}
