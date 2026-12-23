using LaLaLand.Services;
using LaLaLand.Services.Quota;

namespace LaLaLand.Modules;

/// <summary>What is left of AI subscriptions and API balances. Never takes the pill; one account may own the ring.</summary>
public sealed class QuotaModule : IIslandModule
{
    private readonly QuotaService _quota;
    private readonly SettingsService _settings;

    public QuotaModule(QuotaService quota, SettingsService settings)
    {
        _quota = quota;
        _settings = settings;
        quota.Changed += () => Changed?.Invoke();
    }

    public string Title => "额度";
    public string Glyph => char.ConvertFromUtf32(0xE9D9);
    public bool Enabled => _settings.Current.QuotaEnabled;
    public ModulePresence Presence => ModulePresence.None;
    public string PillText => "";
    public bool ShowRing => Enabled && Progress is not null;
    public double? Progress => _quota.Accounts.FirstOrDefault(a => a.Id == _settings.Current.QuotaRingAccount) is { } account
        ? _quota.State(account).Reading?.Tightest?.Left : null;
    public TimeSpan? NextRefresh => TimeSpan.FromMinutes(1); // "resets in …"
    public event Action? Changed;
    /// <summary>Someone is looking: a reading older than two minutes is worth a new one.</summary>
    public void OnOpened() => _ = _quota.RefreshAsync(TimeSpan.FromMinutes(2));
    public ModuleCard CreateCard() => new QuotaCard(_quota);
}
