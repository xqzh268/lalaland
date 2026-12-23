namespace LaLaLand.Models;

/// <summary>What a settings change touches, so listeners only redo the work that depends on it.</summary>
[Flags]
public enum SettingsArea
{
    None = 0,
    /// <summary>Anchor, display and offsets.</summary>
    Placement = 1 << 0,
    /// <summary>Zoom, widths, heights and corner radius.</summary>
    Size = 1 << 1,
    Material = 1 << 2,
    /// <summary>What the collapsed pill shows and how it fits its text.</summary>
    Collapsed = 1 << 3,
    /// <summary>Fonts, translations, sweep, offsets: everything about showing lyrics except their colour.</summary>
    Lyrics = 1 << 4,
    LyricPaint = 1 << 5,
    /// <summary>Which providers are asked and how their results are ranked.</summary>
    LyricSources = 1 << 6,
    Motion = 1 << 7,
    ClickThrough = 1 << 8,
    /// <summary>When the island is shown and how it behaves over full-screen apps.</summary>
    Visibility = 1 << 9,
    PlayerSource = 1 << 10,
    Hotkeys = 1 << 11,
    /// <summary>Read at the moment of use; nothing has to be refreshed.</summary>
    OnDemand = 1 << 12,
    /// <summary>Which small tools (timer, clock) the island offers.</summary>
    Modules = 1 << 13,
    All = (1 << 14) - 1,
}

/// <summary>
/// Finds out which areas differ from the last look. Comparing with a remembered snapshot (rather than around each
/// mutation) also catches values that were applied to the live settings beforehand, e.g. while dragging the island.
/// </summary>
public sealed class SettingsTracker
{
    /// <summary>Every setting with its area. A test checks that no property is missing.</summary>
    internal static readonly (string Name, SettingsArea Area, Func<AppSettings, object?> Read)[] Fields =
    [
        (nameof(AppSettings.Position), SettingsArea.Placement, s => s.Position),
        (nameof(AppSettings.DisplayIndex), SettingsArea.Placement, s => s.DisplayIndex),
        (nameof(AppSettings.OffsetX), SettingsArea.Placement, s => s.OffsetX),
        (nameof(AppSettings.OffsetY), SettingsArea.Placement, s => s.OffsetY),

        (nameof(AppSettings.CornerRadius), SettingsArea.Size, s => s.CornerRadius),
        (nameof(AppSettings.Scale), SettingsArea.Size, s => s.Scale),
        (nameof(AppSettings.CollapsedWidth), SettingsArea.Size, s => s.CollapsedWidth),
        (nameof(AppSettings.ExpandedWidth), SettingsArea.Size, s => s.ExpandedWidth),
        (nameof(AppSettings.LyricsPanelHeight), SettingsArea.Size, s => s.LyricsPanelHeight),

        (nameof(AppSettings.Material), SettingsArea.Material, s => s.Material),
        (nameof(AppSettings.Theme), SettingsArea.Material, s => s.Theme),
        (nameof(AppSettings.SolidColor), SettingsArea.Material, s => s.SolidColor),
        (nameof(AppSettings.BackdropDim), SettingsArea.Material, s => s.BackdropDim),

        (nameof(AppSettings.CollapsedStyle), SettingsArea.Collapsed, s => s.CollapsedStyle),
        (nameof(AppSettings.ShowVisualizer), SettingsArea.Collapsed, s => s.ShowVisualizer),
        (nameof(AppSettings.FitCollapsedToLyrics), SettingsArea.Collapsed, s => s.FitCollapsedToLyrics),
        (nameof(AppSettings.CollapsedTwoLineLyrics), SettingsArea.Collapsed, s => s.CollapsedTwoLineLyrics),

        (nameof(AppSettings.CollapsedShowTranslation), SettingsArea.Lyrics, s => s.CollapsedShowTranslation),
        (nameof(AppSettings.LyricFlowAroundCover), SettingsArea.Lyrics, s => s.LyricFlowAroundCover),
        (nameof(AppSettings.WordSweep), SettingsArea.Lyrics, s => s.WordSweep),
        (nameof(AppSettings.LyricFontFamily), SettingsArea.Lyrics, s => s.LyricFontFamily),
        (nameof(AppSettings.LyricChineseFontFamily), SettingsArea.Lyrics, s => s.LyricChineseFontFamily),
        (nameof(AppSettings.LyricEnglishFontFamily), SettingsArea.Lyrics, s => s.LyricEnglishFontFamily),
        (nameof(AppSettings.LyricFontSize), SettingsArea.Lyrics, s => s.LyricFontSize),
        (nameof(AppSettings.LyricsEnabled), SettingsArea.Lyrics, s => s.LyricsEnabled),
        (nameof(AppSettings.ShowTranslation), SettingsArea.Lyrics, s => s.ShowTranslation),
        (nameof(AppSettings.ShowRomaji), SettingsArea.Lyrics, s => s.ShowRomaji),
        (nameof(AppSettings.LyricOffsetMs), SettingsArea.Lyrics, s => s.LyricOffsetMs),
        (nameof(AppSettings.SongLyricCalibrations), SettingsArea.Lyrics, s => Entries(s.SongLyricCalibrations)),

        (nameof(AppSettings.LyricFontColor), SettingsArea.LyricPaint, s => s.LyricFontColor),
        (nameof(AppSettings.LyricColorMode), SettingsArea.LyricPaint, s => s.LyricColorMode),
        (nameof(AppSettings.LyricGradientStrength), SettingsArea.LyricPaint, s => s.LyricGradientStrength),
        (nameof(AppSettings.LyricOpacity), SettingsArea.LyricPaint, s => s.LyricOpacity),

        (nameof(AppSettings.EnableNeteaseLyrics), SettingsArea.LyricSources, s => s.EnableNeteaseLyrics),
        (nameof(AppSettings.EnableQqMusicLyrics), SettingsArea.LyricSources, s => s.EnableQqMusicLyrics),
        (nameof(AppSettings.EnableLrclibLyrics), SettingsArea.LyricSources, s => s.EnableLrclibLyrics),
        (nameof(AppSettings.EnableKugouLyrics), SettingsArea.LyricSources, s => s.EnableKugouLyrics),
        (nameof(AppSettings.LyricPreference), SettingsArea.LyricSources, s => s.LyricPreference),

        (nameof(AppSettings.DropletEffect), SettingsArea.Motion, s => s.DropletEffect),
        (nameof(AppSettings.Motion), SettingsArea.Motion, s => s.Motion),

        (nameof(AppSettings.ClickThroughLocked), SettingsArea.ClickThrough, s => s.ClickThroughLocked),

        (nameof(AppSettings.HideWhenIdle), SettingsArea.Visibility, s => s.HideWhenIdle),
        (nameof(AppSettings.IsIslandVisible), SettingsArea.Visibility, s => s.IsIslandVisible),
        (nameof(AppSettings.TopmostGuard), SettingsArea.Visibility, s => s.TopmostGuard),
        (nameof(AppSettings.YieldToExclusiveFullscreen), SettingsArea.Visibility, s => s.YieldToExclusiveFullscreen),
        // Also decides whether the material and the pill use their cheap in-game versions.
        (nameof(AppSettings.GamePresentation), SettingsArea.Visibility | SettingsArea.Material | SettingsArea.Collapsed, s => s.GamePresentation),

        (nameof(AppSettings.Source), SettingsArea.PlayerSource, s => s.Source),
        (nameof(AppSettings.Hotkeys), SettingsArea.Hotkeys, s => Entries(s.Hotkeys)),

        (nameof(AppSettings.TimerEnabled), SettingsArea.Modules, s => s.TimerEnabled),
        (nameof(AppSettings.ShowIdleClock), SettingsArea.Modules, s => s.ShowIdleClock),
        (nameof(AppSettings.PomodoroFocusMinutes), SettingsArea.Modules, s => s.PomodoroFocusMinutes),
        (nameof(AppSettings.PomodoroShortBreakMinutes), SettingsArea.Modules, s => s.PomodoroShortBreakMinutes),
        (nameof(AppSettings.PomodoroLongBreakMinutes), SettingsArea.Modules, s => s.PomodoroLongBreakMinutes),
        (nameof(AppSettings.PomodoroRounds), SettingsArea.Modules, s => s.PomodoroRounds),
        (nameof(AppSettings.QuotaEnabled), SettingsArea.Modules, s => s.QuotaEnabled),
        (nameof(AppSettings.QuotaRefreshMinutes), SettingsArea.Modules, s => s.QuotaRefreshMinutes),
        (nameof(AppSettings.QuotaRingAccount), SettingsArea.Modules, s => s.QuotaRingAccount),
        (nameof(AppSettings.QuotaAlerts), SettingsArea.OnDemand, s => s.QuotaAlerts),
        (nameof(AppSettings.QuotaAlertPercent), SettingsArea.OnDemand, s => s.QuotaAlertPercent),
        (nameof(AppSettings.PomodoroAutoContinue), SettingsArea.OnDemand, s => s.PomodoroAutoContinue),
        (nameof(AppSettings.TimerSound), SettingsArea.OnDemand, s => s.TimerSound),

        (nameof(AppSettings.HoverExpandDelayMs), SettingsArea.OnDemand, s => s.HoverExpandDelayMs),
        (nameof(AppSettings.CollapseDelayMs), SettingsArea.OnDemand, s => s.CollapseDelayMs),
        (nameof(AppSettings.PeekOnTrackChange), SettingsArea.OnDemand, s => s.PeekOnTrackChange),
        (nameof(AppSettings.ClickToShowLyrics), SettingsArea.OnDemand, s => s.ClickToShowLyrics),
        (nameof(AppSettings.AutoCheckUpdates), SettingsArea.OnDemand, s => s.AutoCheckUpdates),
        (nameof(AppSettings.VolumeStep), SettingsArea.OnDemand, s => s.VolumeStep),
        // Written by the app itself and only persisted: never reported.
        (nameof(AppSettings.PlayerVolumes), SettingsArea.None, _ => null),
        (nameof(AppSettings.NotifiedUpdateVersion), SettingsArea.None, _ => null),
    ];

    private object?[] _last;

    public SettingsTracker(AppSettings settings) => _last = Snapshot(settings);

    /// <summary>The areas changed since the previous call (or construction).</summary>
    public SettingsArea TakeChanges(AppSettings settings)
    {
        var now = Snapshot(settings);
        var changed = SettingsArea.None;
        for (int i = 0; i < now.Length; i++)
        {
            if (!Same(now[i], _last[i]))
                changed |= Fields[i].Area;
        }
        _last = now;
        return changed;
    }

    private static object?[] Snapshot(AppSettings settings) => Array.ConvertAll(Fields, f => f.Read(settings));

    private static bool Same(object? a, object? b) =>
        a is Array x && b is Array y
            ? x.Length == y.Length && x.Cast<object?>().ToHashSet().SetEquals(y.Cast<object?>())
            : Equals(a, b);

    /// <summary>The dictionaries are edited in place, so their entries (immutable records) have to be copied.</summary>
    private static KeyValuePair<TKey, TValue>[] Entries<TKey, TValue>(Dictionary<TKey, TValue> source) where TKey : notnull => [.. source];
}
