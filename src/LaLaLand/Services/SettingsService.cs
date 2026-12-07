using System.Text.Json;
using System.Text.Json.Serialization;
using LaLaLand.Models;
using Microsoft.UI.Dispatching;

namespace LaLaLand.Services;

/// <summary>Loads / persists <see cref="AppSettings"/> as JSON under %AppData%\LaLaLand.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions s_json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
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
        _path = Path.Combine(DataDirectory, "settings.json");
        IsFirstRun = persist && !File.Exists(_path);
        Current = Load(_path);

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
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, s_json));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving settings failed", ex);
        }
    }

    public string ExportJson() => JsonSerializer.Serialize(Current, s_json);

    public bool TryImportJson(string json, out string? error)
    {
        try
        {
            var imported = JsonSerializer.Deserialize<AppSettings>(json, s_json);
            if (imported is null)
            {
                error = "配置文件内容为空或格式无效";
                return false;
            }
            Normalize(imported);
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
        Normalize(defaults);
        Current.CopyFrom(defaults);
        Changed?.Invoke();
        LyricPaintChanged?.Invoke();
        SaveNow();
    }

    private static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), s_json);
                if (settings != null)
                {
                    Normalize(settings);
                    return settings;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Loading settings failed, using defaults", ex);
        }
        return new AppSettings();
    }

    private static void Normalize(AppSettings settings)
    {
        settings.SongLyricCalibrations ??= new();
        settings.Hotkeys ??= AppSettings.DefaultHotkeys();
        settings.LyricChineseFontFamily ??= settings.LyricFontFamily ?? "";
        settings.LyricEnglishFontFamily ??= settings.LyricFontFamily ?? "";
        settings.LyricFontColor = Controls.LyricColors.Hex(Controls.LyricColors.Parse(settings.LyricFontColor));
        settings.LyricGradientStrength = Controls.LyricColors.Unit(settings.LyricGradientStrength);
        settings.LyricOpacity = Controls.LyricColors.Unit(settings.LyricOpacity);
        settings.LyricFontSize = double.IsFinite(settings.LyricFontSize) ? Math.Clamp(settings.LyricFontSize, 12, 28) : 18;
        settings.LyricsPanelHeight = double.IsFinite(settings.LyricsPanelHeight) ? Math.Clamp(settings.LyricsPanelHeight, 160, 420) : 236;
        // Fill in actions added in newer versions
        foreach (var (action, binding) in AppSettings.DefaultHotkeys())
            settings.Hotkeys.TryAdd(action, binding);
    }
}
