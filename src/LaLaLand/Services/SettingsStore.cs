using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LaLaLand.Models;

namespace LaLaLand.Services;

/// <summary>
/// Reads and writes the settings file. A file that cannot be parsed is backed up and read item by item; a file that
/// cannot be read or backed up is never overwritten automatically. With <c>persist: false</c> nothing is written.
/// </summary>
public sealed class SettingsStore(string path, bool persist, Action<string, Exception?>? log = null)
{
    private const int MaxBackups = 3;
    private const int ReadAttempts = 5;
    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(100);

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>True while the file on disk holds something that has been neither loaded nor backed up.</summary>
    public bool IsProtected { get; private set; }

    public AppSettings Load()
    {
        byte[]? content;
        try
        {
            content = ReadWithRetry();
        }
        catch (Exception ex)
        {
            // Not corrupt, just unavailable (locked, no access): run on defaults and leave the file alone.
            IsProtected = true;
            log?.Invoke("Settings file cannot be read; using defaults and not overwriting it in this run", ex);
            return Normalized(new AppSettings());
        }
        if (content is null)
            return Normalized(new AppSettings());

        string text = Decode(content);
        try
        {
            if (JsonSerializer.Deserialize<AppSettings>(text, Json) is { } settings)
                return Normalized(settings);
            log?.Invoke("Settings file is empty", null);
        }
        catch (Exception ex)
        {
            log?.Invoke("Loading settings failed, recovering what is readable", ex);
        }

        if (persist)
            IsProtected = !TryBackup(content);
        return Normalized(Recover(text));
    }

    /// <summary>Writes through a temporary file; does nothing while the original is protected.</summary>
    public void Save(AppSettings settings)
    {
        if (!persist || IsProtected)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            log?.Invoke("Saving settings failed", ex);
        }
    }

    /// <summary>
    /// For an explicit replacement of all settings (import, reset): lifts the protection once the original has been
    /// backed up.
    /// </summary>
    public void AllowReplace()
    {
        if (!persist || !IsProtected)
            return;
        try
        {
            if (ReadWithRetry() is { } content && !TryBackup(content))
                return;
            IsProtected = false;
        }
        catch (Exception ex)
        {
            log?.Invoke("Settings file still cannot be read; it is left unchanged", ex);
        }
    }

    public static void Normalize(AppSettings settings)
    {
        settings.SongLyricCalibrations ??= new();
        foreach (var key in settings.SongLyricCalibrations.Where(p => p.Value is null).Select(p => p.Key).ToList())
            settings.SongLyricCalibrations.Remove(key);
        settings.Hotkeys ??= AppSettings.DefaultHotkeys();
        var volumes = new ConcurrentDictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, level) in settings.PlayerVolumes ?? new())
        {
            if (PlayerKey.IsValid(key) && double.IsFinite(level) && level > 0 && level <= 1)
                volumes[key] = level;
        }
        settings.PlayerVolumes = volumes;
        settings.SolidColor ??= new AppSettings().SolidColor;
        settings.LyricFontFamily ??= "";
        settings.PomodoroFocusMinutes = Math.Clamp(settings.PomodoroFocusMinutes, 1, 180);
        settings.PomodoroShortBreakMinutes = Math.Clamp(settings.PomodoroShortBreakMinutes, 1, 60);
        settings.PomodoroLongBreakMinutes = Math.Clamp(settings.PomodoroLongBreakMinutes, 1, 120);
        settings.PomodoroRounds = Math.Clamp(settings.PomodoroRounds, 1, 12);
        settings.QuotaRefreshMinutes = Math.Clamp(settings.QuotaRefreshMinutes, 1, 240);
        settings.QuotaAlertPercent = Math.Clamp(settings.QuotaAlertPercent, 6, 90);
        settings.QuotaRingAccount ??= "";
        settings.NotifiedUpdateVersion ??= "";
        if (!Enum.IsDefined(settings.Motion))
            settings.Motion = MotionPreference.System;
        settings.LyricChineseFontFamily ??= settings.LyricFontFamily;
        settings.LyricEnglishFontFamily ??= settings.LyricFontFamily;
        settings.LyricFontColor = Controls.LyricColors.Hex(Controls.LyricColors.Parse(settings.LyricFontColor));
        settings.LyricGradientStrength = Controls.LyricColors.Unit(settings.LyricGradientStrength);
        settings.LyricOpacity = Controls.LyricColors.Unit(settings.LyricOpacity);
        settings.LyricFontSize = double.IsFinite(settings.LyricFontSize) ? Math.Clamp(settings.LyricFontSize, 12, 28) : 18;
        settings.LyricsPanelHeight = double.IsFinite(settings.LyricsPanelHeight) ? Math.Clamp(settings.LyricsPanelHeight, 160, 420) : 236;
        // Fill in actions added in newer versions
        foreach (var (action, binding) in AppSettings.DefaultHotkeys())
            settings.Hotkeys.TryAdd(action, binding);
    }

    private static AppSettings Normalized(AppSettings settings)
    {
        Normalize(settings);
        return settings;
    }

    /// <summary>The file's bytes, or null when there is no file. Throws when it exists but stays unreadable.</summary>
    private byte[]? ReadWithRetry()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (attempt < ReadAttempts && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(ReadRetryDelay); // antivirus, sync tools, or the main process replacing the file
            }
        }
    }

    private static string Decode(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ---------------------------------------------------------------- item by item recovery

    /// <summary>Keeps every property (and dictionary entry) that can be read; everything else stays at its default.</summary>
    private AppSettings Recover(string text)
    {
        var settings = new AppSettings();
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return settings;
            foreach (var property in typeof(AppSettings).GetProperties())
            {
                if (!document.RootElement.TryGetProperty(property.Name, out var element))
                    continue;
                if (typeof(IDictionary).IsAssignableFrom(property.PropertyType))
                    RecoverEntries(element, property.PropertyType, value => property.SetValue(settings, value));
                else if (TryRead(element.GetRawText(), property.PropertyType, out var value))
                    property.SetValue(settings, value);
                else
                    log?.Invoke($"Setting {property.Name} is invalid; using its default", null);
            }
        }
        catch (JsonException ex)
        {
            log?.Invoke("Settings file is not valid JSON; using defaults", ex);
        }
        return settings;
    }

    private void RecoverEntries(JsonElement element, Type type, Action<object> assign)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return;
        var result = (IDictionary)Activator.CreateInstance(type)!;
        foreach (var entry in element.EnumerateObject())
        {
            // Deserializing one entry at a time reuses the serializer's rules for both key and value.
            string single = string.Create(CultureInfo.InvariantCulture,
                $"{{{JsonSerializer.Serialize(entry.Name)}:{entry.Value.GetRawText()}}}");
            if (TryRead(single, type, out var parsed))
            {
                foreach (DictionaryEntry pair in (IDictionary)parsed!)
                    result[pair.Key] = pair.Value;
            }
            else
            {
                log?.Invoke($"Dropped an invalid settings entry: {entry.Name}", null);
            }
        }
        assign(result);
    }

    private static bool TryRead(string json, Type type, out object? value)
    {
        try
        {
            value = JsonSerializer.Deserialize(json, type, Json);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException or InvalidOperationException)
        {
            value = null;
            return false;
        }
    }

    // ---------------------------------------------------------------- backups of unreadable files

    /// <summary>Copies the content aside as settings.corrupt-yyyyMMdd-HHmmss.json and keeps only a few of those.</summary>
    private bool TryBackup(byte[] content)
    {
        try
        {
            string directory = Path.GetDirectoryName(path)!;
            string prefix = Path.GetFileNameWithoutExtension(path) + ".corrupt-";
            var pattern = new Regex("^" + Regex.Escape(prefix) + @"(\d{8}-\d{6})(?:-(\d+))?\.json$");
            var backups = Directory.EnumerateFiles(directory)
                .Select(file => (File: file, Match: pattern.Match(Path.GetFileName(file))))
                .Where(b => b.Match.Success)
                .Select(b => (b.File, Stamp: b.Match.Groups[1].Value,
                    Number: int.TryParse(b.Match.Groups[2].Value, out int n) ? n : 1))
                .OrderBy(b => b.Stamp, StringComparer.Ordinal)
                .ThenBy(b => b.Number)
                .ToList();
            // Restarting on the same bad file must not push older, different backups out.
            if (backups.Count > 0 && File.ReadAllBytes(backups[^1].File).AsSpan().SequenceEqual(content))
                return true;

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            // Never reuse a name freed by pruning: it would sort as the oldest and be pruned next.
            int number = backups.Where(b => b.Stamp == stamp).Select(b => b.Number).DefaultIfEmpty(0).Max() + 1;
            string target = Path.Combine(directory, number == 1 ? $"{prefix}{stamp}.json" : $"{prefix}{stamp}-{number}.json");
            using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                stream.Write(content);
            log?.Invoke($"Settings backed up as {Path.GetFileName(target)}", null);

            foreach (var old in backups.Take(Math.Max(0, backups.Count + 1 - MaxBackups)).Select(b => b.File))
            {
                try { File.Delete(old); }
                catch (Exception ex) { log?.Invoke("Removing an old settings backup failed", ex); }
            }
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke("Backing up the settings file failed; it is not overwritten in this run", ex);
            return false;
        }
    }
}
