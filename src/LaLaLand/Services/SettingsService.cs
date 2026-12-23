using System.Text.Json;
using LaLaLand.Models;
using Microsoft.UI.Dispatching;

namespace LaLaLand.Services;

/// <summary>Loads / persists <see cref="AppSettings"/> as JSON under %AppData%\LaLaLand.</summary>
public sealed class SettingsService
{
    private readonly SettingsStore _store;
    private readonly DispatcherQueueTimer _saveTimer;

    public static string DataDirectory { get; } = ResolveDataDirectory();

    private static string ResolveDataDirectory()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("LALALAND_PANEL_ACCEPTANCE_DIR") is { Length: > 0 } testDirectory)
            return Path.GetFullPath(testDirectory);
#endif
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaLaLand");
    }

    public AppSettings Current { get; }
    public bool IsFirstRun { get; }

    /// <summary>Raised on the UI thread after general settings change.</summary>
    public event Action? Changed;
    /// <summary>Foreground-only changes; listeners can update ink without rebuilding layout or playback.</summary>
    public event Action? LyricPaintChanged;
    private readonly bool _persist;

    public SettingsService(DispatcherQueue dispatcher, bool persist = true)
    {
        _persist = persist;
        var path = Path.Combine(DataDirectory, "settings.json");
        IsFirstRun = persist && !File.Exists(path);
        // A non-persisting instance (media worker) writes nothing, so it does not log either.
        _store = new SettingsStore(path, persist, persist ? Log.Error : null);
        Current = _store.Load();

        _saveTimer = dispatcher.CreateTimer();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(600);
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += (_, _) => SaveNow();
    }

    /// <summary>Applies a mutation, notifies listeners and schedules a debounced save.</summary>
    public void Update(Action<AppSettings> mutate)
    {
        mutate(Current);
        Changed?.Invoke();
        ScheduleSave();
    }

    public void UpdateLyricPaint(LyricColorMode? mode = null, string? color = null,
        double? gradientStrength = null, double? opacity = null)
    {
        var s = Current;
        var nextMode = mode ?? s.LyricColorMode;
        string nextColor = color is null ? s.LyricFontColor : Controls.LyricColors.Hex(Controls.LyricColors.Parse(color));
        double nextStrength = gradientStrength.HasValue ? Controls.LyricColors.Unit(gradientStrength.Value) : s.LyricGradientStrength;
        double nextOpacity = opacity.HasValue ? Controls.LyricColors.Unit(opacity.Value) : s.LyricOpacity;
        if (nextMode == s.LyricColorMode && nextColor == s.LyricFontColor &&
            nextStrength == s.LyricGradientStrength && nextOpacity == s.LyricOpacity) return;
        s.LyricColorMode = nextMode;
        s.LyricFontColor = nextColor;
        s.LyricGradientStrength = nextStrength;
        s.LyricOpacity = nextOpacity;
        LyricPaintChanged?.Invoke();
        ScheduleSave();
    }

    /// <summary>
    /// Persists a value that was already applied to <see cref="Current"/> without raising <see cref="Changed"/>:
    /// nothing in the UI is built from the remembered player volumes.
    /// </summary>
    public void SaveSoon() => ScheduleSave();

    private void ScheduleSave()
    {
        if (!_persist) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        if (!_persist) return;
        _store.Save(Current);
    }

    public string ExportJson() => JsonSerializer.Serialize(Current, SettingsStore.Json);

    public bool TryImportJson(string json, out string? error)
    {
        try
        {
            var imported = JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.Json);
            if (imported is null)
            {
                error = "配置文件内容为空或格式无效";
                return false;
            }
            SettingsStore.Normalize(imported);
            _store.AllowReplace();
            Current.CopyFrom(imported);
            Changed?.Invoke();
            LyricPaintChanged?.Invoke();
            SaveNow();
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void ResetToDefaults()
    {
        var defaults = new AppSettings();
        SettingsStore.Normalize(defaults);
        _store.AllowReplace();
        Current.CopyFrom(defaults);
        Changed?.Invoke();
        LyricPaintChanged?.Invoke();
        SaveNow();
    }
}
