using System.Globalization;
using LaLaLand.Models;
using LaLaLand.Services;

namespace LaLaLand.Modules;

/// <summary>Time and date while nothing is playing.</summary>
public sealed class ClockModule : IIslandModule
{
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
    private readonly SettingsService _settings;

    public ClockModule(SettingsService settings)
    {
        _settings = settings;
        settings.Changed += areas => { if (areas.HasFlag(SettingsArea.Modules)) Changed?.Invoke(); };
    }

    public string Title => "时钟";
    public string Glyph => char.ConvertFromUtf32(0xE823);
    public bool Enabled => _settings.Current.ShowIdleClock;
    public ModulePresence Presence => Enabled ? ModulePresence.Ambient : ModulePresence.None;
    public string PillText => DateTime.Now.ToString("H:mm · M月d日 ddd", Chinese);
    public bool ShowRing => false;
    public double? Progress => null;
    public TimeSpan? NextRefresh => TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(DateTime.Now.Ticks % TimeSpan.TicksPerMinute) + TimeSpan.FromMilliseconds(20);
    public event Action? Changed;
    public ModuleCard? CreateCard() => null;
}
