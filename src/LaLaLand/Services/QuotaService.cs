using System.Text.Json;
using LaLaLand.Models;
using LaLaLand.Services.Quota;
using Microsoft.UI.Dispatching;

namespace LaLaLand.Services;

public sealed record QuotaState(QuotaReading? Reading, string? Error, DateTimeOffset? UpdatedAt, bool Loading)
{
    public static readonly QuotaState Empty = new(null, null, null, false);
}

/// <summary>
/// The user's quota accounts and their latest readings. Accounts live in their own file (quota.json) so a settings
/// backup never contains keys, not even encrypted ones. Polls only while the feature is on and the panel visible.
/// </summary>
public sealed class QuotaService : IDisposable
{
    private sealed class FileContent
    {
        public List<QuotaAccount> Accounts { get; set; } = [];
        public Dictionary<string, int> Levels { get; set; } = [];
    }

    private readonly SettingsService _settings;
    private readonly DispatcherQueueTimer _timer;
    private readonly QuotaClient _client = new();
    public ClaudeStatusLine Claude { get; }
    private readonly CancellationTokenSource _closing = new();
    private readonly Dictionary<string, QuotaState> _states = [];
    private readonly string _path = Path.Combine(SettingsService.DataDirectory, "quota.json");
    private readonly FileContent _content;
    private bool _unreadable; // never overwrite a file that could not be read

    public event Action? Changed;
    /// <summary>An allowance is low, used up or refilled.</summary>
    public event Action<string>? Alert;

    public QuotaService(DispatcherQueue dispatcher, SettingsService settings)
    {
        _settings = settings;
        _content = Load();
        Claude = new ClaudeStatusLine(
#if DEBUG
            // Acceptance runs must never see the real Claude Code settings.
            Environment.GetEnvironmentVariable("LALALAND_PANEL_ACCEPTANCE_DIR") is { Length: > 0 } test ? Path.Combine(test, "claude") :
#endif
            ClaudeStatusLine.DefaultDirectory, SettingsService.DataDirectory);
        _timer = dispatcher.CreateTimer();
        _timer.Tick += (_, _) => _ = RefreshAsync(background: true);
        settings.Changed += OnSettingsChanged;
    }

    public IReadOnlyList<QuotaAccount> Accounts => _content.Accounts;
    public bool IsBusy => _states.Values.Any(s => s.Loading);
    public QuotaState State(QuotaAccount account) => _states.GetValueOrDefault(account.Id) ?? QuotaState.Empty;
    private bool Active => _settings.Current.QuotaEnabled && _settings.Current.IsIslandVisible && Accounts.Count > 0;

    public void Start() => Configure();

    /// <summary>Adds or replaces an account. A null key keeps the stored one.</summary>
    public void Save(QuotaAccount account, string? key)
    {
        if (key is not null)
            account.ProtectedKey = SecretProtector.Protect(key.Trim());
        int index = _content.Accounts.FindIndex(a => a.Id == account.Id);
        if (index < 0) _content.Accounts.Add(account);
        else _content.Accounts[index] = account;
        _states.Remove(account.Id);
        Write();
        Configure();
        Changed?.Invoke();
        if (_settings.Current.QuotaEnabled)
            _ = RefreshAsync(account);
    }

    public void Remove(QuotaAccount account)
    {
        _content.Accounts.RemoveAll(a => a.Id == account.Id);
        _states.Remove(account.Id);
        foreach (var key in _content.Levels.Keys.Where(k => k.StartsWith(account.Id + "|")).ToList())
            _content.Levels.Remove(key);
        Write();
        Configure();
        Changed?.Invoke();
    }

    public void MoveUp(QuotaAccount account)
    {
        int index = _content.Accounts.IndexOf(account);
        if (index <= 0)
            return;
        _content.Accounts.RemoveAt(index);
        _content.Accounts.Insert(index - 1, account);
        Write();
        Changed?.Invoke();
    }

    public bool Has(CcSwitchEntry entry) => Accounts.Any(a => a.BaseUrl == entry.BaseUrl && SecretProtector.Unprotect(a.ProtectedKey) == entry.Key);

    /// <summary>Refreshes everything older than <paramref name="maxAge"/>.</summary>
    /// <param name="background">Nobody asked: a tool that failed (perhaps signed out) is not started again and again.</param>
    public async Task RefreshAsync(TimeSpan? maxAge = null, bool background = false)
    {
        var due = Accounts.Where(a => maxAge is null || State(a).UpdatedAt is not { } at || DateTimeOffset.UtcNow - at > maxAge)
            .Where(a => !(background && a.Kind == QuotaKind.Antigravity && State(a).Error is not null)).ToList();
        await Task.WhenAll(due.Select(RefreshAsync));
    }

    private async Task RefreshAsync(QuotaAccount account)
    {
        var before = State(account);
        if (before.Loading || _closing.IsCancellationRequested)
            return;
        Set(account, before with { Loading = true });
        QuotaState after;
        try
        {
            var reading = await FetchAsync(account);
            after = new(reading, null, DateTimeOffset.UtcNow, false);
        }
        catch (OperationCanceledException) { return; }
        catch (QuotaException ex)
        {
            Log.Info($"Quota query failed ({account.Kind}): {ex.Message}");
            after = before with { Error = ex.Message, UpdatedAt = DateTimeOffset.UtcNow, Loading = false };
        }
        catch (Exception ex)
        {
            Log.Error($"Quota query failed ({account.Kind}): {ex.GetType().Name}"); // details could quote the answer
            after = before with { Error = "查询失败", UpdatedAt = DateTimeOffset.UtcNow, Loading = false };
        }
        if (_closing.IsCancellationRequested || !_content.Accounts.Contains(account))
            return; // edited or removed meanwhile
        Set(account, after);
        if (after.Error is null)
            CheckAlerts(account, after.Reading!);
    }

    private Task<QuotaReading> FetchAsync(QuotaAccount account)
    {
        switch (account.Kind)
        {
            case QuotaKind.Codex: return Task.Run(() => CodexQuota.FetchAsync(_closing.Token));
            case QuotaKind.Antigravity: return Task.Run(() => AntigravityQuota.FetchAsync(_closing.Token));
            case QuotaKind.Claude: return Task.Run(() => Claude.Read(DateTimeOffset.UtcNow));
        }
        string key = SecretProtector.Unprotect(account.ProtectedKey) ?? throw new QuotaException("密钥无法解密，请重新填写");
        if (key.Length == 0 && QuotaProviders.Info(account.Kind).NeedsKey && account.Kind != QuotaKind.Custom)
            throw new QuotaException("尚未填写密钥");
        return _client.FetchAsync(account, key, _closing.Token);
    }

    private void CheckAlerts(QuotaAccount account, QuotaReading reading)
    {
        var levels = new Dictionary<string, int>(_content.Levels);
        var messages = QuotaAlerts.Evaluate(_content.Levels, account, reading, _settings.Current.QuotaAlertPercent / 100.0);
        if (levels.Count != _content.Levels.Count || levels.Except(_content.Levels).Any())
            Write();
        if (messages.Count > 0 && _settings.Current.QuotaAlerts)
            Alert?.Invoke(string.Join("；", messages));
    }

    private void Set(QuotaAccount account, QuotaState state)
    {
        _states[account.Id] = state;
        Changed?.Invoke();
    }

    private void OnSettingsChanged(SettingsArea areas)
    {
        if ((areas & (SettingsArea.Modules | SettingsArea.Visibility)) == 0)
            return;
        Configure();
        if (areas.HasFlag(SettingsArea.Modules))
            Changed?.Invoke();
    }

    private void Configure()
    {
        if (!Active)
        {
            _timer.Stop();
            return;
        }
        var interval = TimeSpan.FromMinutes(Math.Clamp(_settings.Current.QuotaRefreshMinutes, 1, 240));
        if (_timer.IsRunning && _timer.Interval == interval)
            return;
        _timer.Stop();
        _timer.Interval = interval;
        _timer.Start();
        _ = RefreshAsync(interval, background: true); // catch up with what was missed while paused
    }

    private FileContent Load()
    {
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<FileContent>(File.ReadAllText(_path), SettingsStore.Json) is { } content)
            {
                content.Accounts = content.Accounts?.Where(a => a is { Id.Length: > 0 } && Enum.IsDefined(a.Kind)).ToList() ?? [];
                content.Levels ??= [];
                return content;
            }
        }
        catch (Exception ex)
        {
            _unreadable = true;
            Log.Error("Loading quota accounts failed; the file is left unchanged", ex);
        }
        return new();
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (_unreadable)
            {
                File.Move(_path, _path + ".corrupt", overwrite: true);
                _unreadable = false;
            }
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_content, SettingsStore.Json));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving quota accounts failed", ex);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _settings.Changed -= OnSettingsChanged;
        _closing.Cancel();
    }
}
