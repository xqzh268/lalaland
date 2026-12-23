using LaLaLand.Interop;
using LaLaLand.Models;
using LaLaLand.Modules;
using LaLaLand.Services;
using LaLaLand.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace LaLaLand;

public partial class App : Application
{
    private const string InstanceMutexName = "LaLaLand.SingleInstance.7f3c2a";
    private const string ActivateEventName = "LaLaLand.Activate.7f3c2a";
    private static readonly string RunningMarker = Path.Combine(SettingsService.DataDirectory, "running.marker");

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;
    private DispatcherQueue _dispatcher = null!;

    private MessageWindow _messageWindow = null!;
    private TrayIcon _tray = null!;
    private IslandWindow? _island;
    private SettingsWindow? _settingsWindow;

    public static SettingsService Settings { get; private set; } = null!;
    public static MediaService Media { get; private set; } = null!;
    public static LyricsService Lyrics { get; private set; } = null!;
    public static AppleMusicAutomation AppleMusic { get; private set; } = null!;
    public static FavoriteService Favorites { get; private set; } = null!;
    public static UpdateService Updates { get; private set; } = null!;
    public static VolumeService Volume { get; private set; } = null!;
    public static HotkeyService Hotkeys { get; private set; } = null!;
    public static TimerService Timer { get; private set; } = null!;
    /// <summary>Small tools the island can host, in order of priority.</summary>
    public static IReadOnlyList<IIslandModule> Modules { get; private set; } = [];
    private TimerModule _timerModule = null!;
    public static QuotaService Quota { get; private set; } = null!;
    private QuotaModule _quotaModule = null!;
    public static MemoryTrimmer? Trimmer { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled exception", e.Exception);
            e.Handled = true;
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        string mutexName = InstanceMutexName, eventName = ActivateEventName;
#if DEBUG
        if (PanelAcceptanceDirectory is not null)
        {
            mutexName += "." + Environment.ProcessId;
            eventName += "." + Environment.ProcessId;
        }
#endif
        _instanceMutex = new Mutex(true, mutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // Already running: ask the existing instance to open its settings, then leave.
            try
            {
                // Let the running instance take the foreground for its settings window.
                Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                EventWaitHandle.OpenExisting(eventName).Set();
            }
            catch
            {
            }
            Exit();
            return;
        }

        // Crash resilience: native faults inside system components (e.g. Windows.Media.MediaControl.dll) cannot be
        // caught in managed code. A tiny watchdog copy of this exe relaunches us after a crash, and a marker file
        // tells the next run what happened.
#if DEBUG
        if (PanelAcceptanceDirectory is null)
#endif
            StartWatchdog();
        try
        {
            Directory.CreateDirectory(SettingsService.DataDirectory);
            if (File.Exists(RunningMarker))
                Log.Info("Previous session ended unexpectedly (crash or forced termination); restarted");
            File.WriteAllText(RunningMarker, Environment.ProcessId.ToString());
        }
        catch
        {
        }

#if DEBUG
        // Test hook for crash recovery (Windows only restarts apps that ran for at least 60 s).
        if (Environment.GetEnvironmentVariable("LALALAND_TEST_CRASH") == "1")
            _ = Task.Delay(TimeSpan.FromSeconds(70)).ContinueWith(_ => Environment.FailFast("LALALAND_TEST_CRASH"));
#endif

        _dispatcher = DispatcherQueue.GetForCurrentThread();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;

        Settings = new SettingsService(_dispatcher);
        AppleMusic = new AppleMusicAutomation();
        Favorites = new FavoriteService(AppleMusic);
        Updates = new UpdateService();
        Media = new MediaService(_dispatcher, Settings, AppleMusic);
        Lyrics = new LyricsService();
#if DEBUG
        if (PanelAcceptanceDirectory is { } lyricTestDirectory)
            Lyrics = new LyricsService(cacheDirectory: Path.Combine(lyricTestDirectory, "lyrics"));
#endif
        SyncLyricsOptions(SettingsArea.All);
        Settings.Changed += SyncLyricsOptions;
        SyncMotion();
        Settings.Changed += OnMotionSettingChanged;
        Volume = new VolumeService(() => Settings.Current.PlayerVolumes);
        // Only persisted: a volume change must not make every listener rebuild (Settings.Update would).
        Volume.MemoryChanged += () => _dispatcher.TryEnqueue(Settings.SaveSoon);

        Timer = new TimerService(_dispatcher, Settings);
        Timer.Completed += OnTimerCompleted;
        _timerModule = new TimerModule(Timer, Settings);
        Quota = new QuotaService(_dispatcher, Settings);
        Quota.Alert += OnQuotaAlert;
        _quotaModule = new QuotaModule(Quota, Settings);
        Modules = [_timerModule, _quotaModule, new ClockModule(Settings)];

        _messageWindow = new MessageWindow();
        _messageWindow.MessageReceived += OnSystemMessage;
        Hotkeys = new HotkeyService(_messageWindow, Settings);
        Hotkeys.Pressed += OnHotkey;

        Settings.Changed += ApplyPanelVisibility;
        ApplyPanelVisibility(SettingsArea.All);

        _tray = new TrayIcon(_messageWindow) { MenuProvider = BuildTrayMenu };
        _tray.LeftClick += TogglePanelVisibility;
        Timer.Restore();
        Quota.Start();
        Media.TrackChanged += UpdateTrayTooltip;
        Media.WorkerFaultChanged += UpdateTrayTooltip;
#if !DEBUG
        StartupService.RepairIfStale();
#endif

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateEvent,
            (_, _) => _dispatcher.TryEnqueue(OpenSettings), null, Timeout.Infinite, executeOnlyOnce: false);

        try
        {
            await Media.InitializeAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Media session manager unavailable", ex);
        }

        Updates.FoundInBackground += version => _dispatcher.TryEnqueue(() => AnnounceUpdate(version));
        Updates.StartBackgroundChecks(() => Settings.Current.AutoCheckUpdates);
        Trimmer = new MemoryTrimmer(_dispatcher);
        Trimmer.Schedule(TimeSpan.FromSeconds(8));
        Log.Info("Started");
        bool isAcceptance = false;
#if DEBUG
        isAcceptance = PanelAcceptanceDirectory is not null;
#endif
        if (!isAcceptance && Settings.IsFirstRun)
        {
            _tray.ShowBalloon("LaLaLand 已启动", "灵动岛会在无播放时自动隐藏，可随时在设置中调整位置、外观与播放源。");
            _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, OpenSettings);
        }
#if DEBUG
        if (PanelAcceptanceDirectory is not null)
        {
            if (Environment.GetEnvironmentVariable("LALALAND_LYRIC_STABILITY_TEST") is { Length: > 0 } stabilityMode)
                await RunLyricStabilityAcceptanceAsync(stabilityMode);
            else if (Environment.GetEnvironmentVariable("LALALAND_TOOLS_TEST") == "1")
                await RunToolsAcceptanceAsync();
            else if (Environment.GetEnvironmentVariable("LALALAND_EXPERIENCE_TEST") == "1")
                await RunExperienceAcceptanceAsync();
            else if (Environment.GetEnvironmentVariable("LALALAND_LYRIC_APPEARANCE_TEST") == "1")
                await RunLyricAppearanceAcceptanceAsync();
            else if (Environment.GetEnvironmentVariable("LALALAND_LYRIC_LAYOUT_FIXTURE") is { Length: > 0 } lyricFixture)
                await RunLyricLayoutAcceptanceAsync(lyricFixture);
            else
                await RunPanelAcceptanceAsync();
        }
#endif
    }

    private static void StartWatchdog()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Environment.ProcessPath!, $"{Program.WatchdogArgument} {Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error("Starting the crash watchdog failed", ex);
        }
    }

    private IntPtr? OnSystemMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        // Resolution / DPI / taskbar changes move the work area.
        if (msg is Native.WM_DISPLAYCHANGE or Native.WM_SETTINGCHANGE && _island is not null)
            _dispatcher.TryEnqueue(() => _island?.UpdatePlacement());
        if (msg == Native.WM_SETTINGCHANGE)
            _dispatcher.TryEnqueue(() =>
            {
                if (SyncMotion())
                    _island?.OnMotionChanged();
            });
        return null;
    }

    private void OnMotionSettingChanged(SettingsArea areas)
    {
        if (areas.HasFlag(SettingsArea.Motion))
            SyncMotion(); // subscribed before the island, which then reads the new value
    }

    /// <returns>True when the effective preference changed.</returns>
    private static bool SyncMotion()
    {
        bool reduced = Settings.Current.Motion switch
        {
            MotionPreference.Full => false,
            MotionPreference.Reduced => true,
            _ => !Native.AreSystemAnimationsEnabled(),
        };
        if (reduced == Controls.Anim.Reduced)
            return false;
        Controls.Anim.Reduced = reduced;
        return true;
    }

    /// <summary>Tells the user about a new version, once per version.</summary>
    private void AnnounceUpdate(string version)
    {
        if (Settings.Current.NotifiedUpdateVersion == version)
            return;
        Settings.Current.NotifiedUpdateVersion = version;
        Settings.SaveSoon();
        _tray.ShowBalloon($"LaLaLand {version} 可以更新了", "点击查看更新内容并安装，也可以稍后在设置 → 关于中更新。", () => OpenSettings(about: true));
    }

    private void OnHotkey(HotkeyAction action)
    {
        // In "peek only" game mode the island stays hidden; reveal it briefly so the action has visible feedback.
        if (action != HotkeyAction.ToggleIsland)
            _island?.RevealInGame();

        switch (action)
        {
            case HotkeyAction.PlayPause:
                _ = Media.TogglePlayPauseAsync();
                break;
            case HotkeyAction.Next:
                _ = Media.NextAsync();
                break;
            case HotkeyAction.Previous:
                _ = Media.PreviousAsync();
                break;
            case HotkeyAction.ToggleFavorite:
                _ = _island is { } favoriteIsland ? favoriteIsland.ToggleFavoriteAsync() : ToggleHiddenFavoriteAsync();
                break;
            case HotkeyAction.ToggleLyrics:
                _island?.ToggleLyricsPinned();
                break;
            case HotkeyAction.ToggleIsland:
                TogglePanelVisibility();
                break;
            case HotkeyAction.VolumeUp:
                _ = _island is { } volumeUpIsland ? volumeUpIsland.ChangeVolumeAsync((float)Settings.Current.VolumeStep) : ChangeHiddenVolumeAsync((float)Settings.Current.VolumeStep);
                break;
            case HotkeyAction.VolumeDown:
                _ = _island is { } volumeDownIsland ? volumeDownIsland.ChangeVolumeAsync(-(float)Settings.Current.VolumeStep) : ChangeHiddenVolumeAsync(-(float)Settings.Current.VolumeStep);
                break;
            case HotkeyAction.ToggleMute:
                _ = _island is { } muteIsland ? muteIsland.ToggleMuteAsync() : ToggleHiddenMuteAsync();
                break;
            case HotkeyAction.ToggleClickThrough:
                Settings.Update(s => s.ClickThroughLocked = !s.ClickThroughLocked);
                break;
            case HotkeyAction.ToggleTimer:
                if (Timer.Engine.IsActive) Timer.Toggle();
                else Timer.StartPomodoro(); // does nothing while the timer is switched off
                break;
            case HotkeyAction.LyricOffsetAdvance:
                _island?.NudgeCurrentSongOffset(200);
                break;
            case HotkeyAction.LyricOffsetDelay:
                _island?.NudgeCurrentSongOffset(-200);
                break;
        }
    }

    private void OnTimerCompleted(TimerCompletion done)
    {
        string text = TimerService.Describe(done, Timer.Plan);
        if (Settings.Current.TimerSound)
            Native.PlaySound("Notification.Reminder", IntPtr.Zero, Native.SND_ALIAS | Native.SND_ASYNC);
        if (_island is { } island)
            island.Alert(_timerModule, text);
        else
            ShowTrayNotice(text);
    }

    private void OnQuotaAlert(string text)
    {
        if (_island is { } island)
            island.Alert(_quotaModule, text, open: false);
        else
            ShowTrayNotice(text);
    }

    /// <summary>Timer entry for the tray and island menus; empty while the timer is switched off.</summary>
    private static IReadOnlyList<TrayIcon.MenuItem> BuildTimerMenu()
    {
        if (!Settings.Current.TimerEnabled)
            return [];
        var e = Timer.Engine;
        List<TrayIcon.MenuItem> items = [];
        if (e.IsActive)
        {
            items.Add(new(e.IsRunning ? "暂停" : e.IsWaiting ? "开始" : "继续", Timer.Toggle));
            if (e.IsPomodoro) items.Add(new("跳过当前阶段", Timer.Skip));
            items.Add(new("停止", Timer.Stop));
            items.Add(TrayIcon.MenuItem.Separator);
        }
        items.Add(new("开始番茄钟", Timer.StartPomodoro));
        items.AddRange(new[] { 5, 10, 25, 45 }.Select(m => new TrayIcon.MenuItem($"倒计时 {m} 分钟", () => Timer.StartCountdown(m))));
        string title = e.IsActive ? $"计时器（{TimerEngine.Name(e.State.Phase)} {TimerEngine.Format(e.Remaining)}）" : "计时器";
        return [new(title, Children: items)];
    }

    public static void ArmIslandDrag() => ((App)Current)._island?.ArmDragPositioning();

    private void SyncLyricsOptions(SettingsArea areas)
    {
        if (!areas.HasFlag(SettingsArea.LyricSources))
            return;
        var s = Settings.Current;
        Lyrics.Options = new LyricLookupOptions(
            s.EnableNeteaseLyrics,
            s.EnableQqMusicLyrics,
            s.EnableLrclibLyrics,
            s.EnableKugouLyrics,
            s.LyricPreference);
    }

    private void TogglePanelVisibility() => Settings.Update(s => s.IsIslandVisible = !s.IsIslandVisible);

    private void ApplyPanelVisibility(SettingsArea areas)
    {
        if (!areas.HasFlag(SettingsArea.Visibility))
            return;
        if (Settings.Current.IsIslandVisible)
        {
            if (_island is null)
            {
                _island = new IslandWindow(Settings, Media, Lyrics, AppleMusic, Volume);
                _island.ContextMenuProvider = BuildIslandContextMenu;
                _island.OpenSettingsRequested += OpenSettingsPage;
                _island.NoticeFallback = ShowTrayNotice;
                Log.Info("Panel enabled");
            }
        }
        else if (_island is { } island)
        {
            // Destroy the window rather than keeping a hidden compositor, timers and audio capture alive.
            _island = null;
            island.ContextMenuProvider = null; // NoticeFallback stays: a favourite may still be in progress
            island.OpenSettingsRequested -= OpenSettingsPage;
            island.Shutdown();
            Trimmer?.Schedule(TimeSpan.FromSeconds(1));
            Log.Info("Panel hidden: only hotkeys remain active");
        }
    }

    private void ShowTrayNotice(string text) => _tray.ShowBalloon("LaLaLand", text);

    private async Task ToggleHiddenFavoriteAsync()
    {
        var source = await Media.GetControlSourceAppIdAsync();
        if (string.IsNullOrEmpty(source))
            return; // nothing is playing
        if (!FavoriteService.Supports(source))
            ShowTrayNotice(FavoriteService.UnsupportedMessage);
        else if (await Favorites.ToggleAsync(source) == AppleMusicAutomation.ToggleResult.Failed)
            ShowTrayNotice(FavoriteService.FailedMessage(source));
    }

    private static readonly StepCoalescer HiddenVolumeSteps = new();

    // A held volume key repeats faster than a hidden player lookup: sum the steps and run one operation at a time.
    private static Task ChangeHiddenVolumeAsync(float delta) => HiddenVolumeSteps.AddAsync(delta,
        () => Media.GetControlSourceAppIdAsync(),
        (source, sum) => Volume.StepAsync(source, sum));

    private static async Task ToggleHiddenMuteAsync() =>
        await Volume.ToggleMuteAsync(await Media.GetControlSourceAppIdAsync());

    private void UpdateTrayTooltip()
    {
        if (Media.IsWorkerFaulted)
        {
            _tray.SetTooltip("LaLaLand\n媒体监听已断开（右键托盘重连）");
            return;
        }
        var track = Media.Track;
        _tray.SetTooltip(track is null ? "LaLaLand" : $"LaLaLand\n{track.Title} — {track.Artist}");
    }

    private IReadOnlyList<TrayIcon.MenuItem> BuildTrayMenu()
    {
        var s = Settings.Current;
        var track = Media.Track;

        TrayIcon.MenuItem Radio<T>(string text, T value, T current, Action<AppSettings, T> set) where T : struct, Enum =>
            new(text, () => Settings.Update(x => set(x, value)), Checked: EqualityComparer<T>.Default.Equals(value, current), Radio: true);

        return
        [
            s.IsIslandVisible && Media.IsWorkerFaulted
                ? new("媒体监听已断开 — 点击重新连接", () => _ = Media.ReconnectWorkerAsync())
                : new(!s.IsIslandVisible ? "面板已隐藏（仅全局快捷键）" : track is null ? "未在播放" : $"♪  {track.Title} — {track.Artist}", Enabled: false),
            TrayIcon.MenuItem.Separator,
            new("隐藏面板（仅保留快捷键）", TogglePanelVisibility, Checked: !s.IsIslandVisible),
            new("锁定鼠标穿透（防误触）", () => Settings.Update(x => x.ClickThroughLocked = !x.ClickThroughLocked), Checked: s.ClickThroughLocked, Enabled: s.IsIslandVisible),
            .. BuildTimerMenu(),
            new("展开歌词", () => _island?.ToggleLyricsPinned(), Checked: _island?.IsLyricsPinned == true, Enabled: s.IsIslandVisible && s.LyricsEnabled),
            new("位置", Children:
            [
                Radio("顶部居中", IslandPosition.TopCenter, s.Position, (x, v) => x.Position = v),
                Radio("左上", IslandPosition.TopLeft, s.Position, (x, v) => x.Position = v),
                Radio("右上", IslandPosition.TopRight, s.Position, (x, v) => x.Position = v),
                Radio("左下", IslandPosition.BottomLeft, s.Position, (x, v) => x.Position = v),
                Radio("底部居中", IslandPosition.BottomCenter, s.Position, (x, v) => x.Position = v),
                Radio("右下", IslandPosition.BottomRight, s.Position, (x, v) => x.Position = v),
            ]),
            new("收起样式", Children:
            [
                Radio("封面 + 单行歌词", CollapsedStyle.CoverAndLyric, s.CollapsedStyle, (x, v) => x.CollapsedStyle = v),
                Radio("纯单行歌词", CollapsedStyle.LyricOnly, s.CollapsedStyle, (x, v) => x.CollapsedStyle = v),
                Radio("封面 + 播放控制", CollapsedStyle.CoverAndControls, s.CollapsedStyle, (x, v) => x.CollapsedStyle = v),
            ]),
            new("材质", Children:
            [
                Radio("亚克力", IslandMaterial.Acrylic, s.Material, (x, v) => x.Material = v),
                Radio("毛玻璃", IslandMaterial.Frosted, s.Material, (x, v) => x.Material = v),
                Radio("液态玻璃", IslandMaterial.LiquidGlass, s.Material, (x, v) => x.Material = v),
                Radio("纯色", IslandMaterial.Solid, s.Material, (x, v) => x.Material = v),
                Radio("封面流光", IslandMaterial.AlbumGlow, s.Material, (x, v) => x.Material = v),
                Radio("全透明", IslandMaterial.Transparent, s.Material, (x, v) => x.Material = v),
            ]),
            new("外观主题", Children:
            [
                Radio("深色（默认）", IslandTheme.Dark, s.Theme, (x, v) => x.Theme = v),
                Radio("浅色", IslandTheme.Light, s.Theme, (x, v) => x.Theme = v),
            ]),
            new("游戏中", Children:
            [
                Radio("性能优化显示", GamePresentation.Optimized, s.GamePresentation, (x, v) => x.GamePresentation = v),
                Radio("仅切歌时短暂出现", GamePresentation.PeekOnly, s.GamePresentation, (x, v) => x.GamePresentation = v),
                Radio("游戏中隐藏", GamePresentation.Hidden, s.GamePresentation, (x, v) => x.GamePresentation = v),
                Radio("完整效果（不优化）", GamePresentation.Full, s.GamePresentation, (x, v) => x.GamePresentation = v),
            ]),
            new("播放源", Children:
            [
                Radio("优先 Apple Music", PlayerSource.PreferAppleMusic, s.Source, (x, v) => x.Source = v),
                Radio("跟随系统当前媒体", PlayerSource.SystemCurrent, s.Source, (x, v) => x.Source = v),
                Radio("仅 Apple Music", PlayerSource.AppleMusicOnly, s.Source, (x, v) => x.Source = v),
                Radio("仅 Spotify", PlayerSource.SpotifyOnly, s.Source, (x, v) => x.Source = v),
                Radio("仅网易云音乐", PlayerSource.NeteaseOnly, s.Source, (x, v) => x.Source = v),
                Radio("仅 QQ 音乐", PlayerSource.QqMusicOnly, s.Source, (x, v) => x.Source = v),
                Radio("仅酷狗音乐", PlayerSource.KugouOnly, s.Source, (x, v) => x.Source = v),
            ]),
            TrayIcon.MenuItem.Separator,
            new("设置…", OpenSettings),
            new(Updates.AvailableVersion is { } version ? $"发现新版本 {version}…" : "检查更新…", () => OpenSettings(about: true)),
            new("开机自启", () => StartupService.SetEnabled(!StartupService.IsEnabled), Checked: StartupService.IsEnabled),
            TrayIcon.MenuItem.Separator,
            new("退出", Quit),
        ];
    }

    private IReadOnlyList<TrayIcon.MenuItem> BuildIslandContextMenu()
    {
        var s = Settings.Current;
        var track = Media.Track;
        var songTrack = track is not null && Media.Duration > TimeSpan.Zero ? track with { Duration = Media.Duration } : track;

        TrayIcon.MenuItem Radio<T>(string text, T value, T current, Action<AppSettings, T> set) where T : struct, Enum =>
            new(text, () => Settings.Update(x => set(x, value)), Checked: EqualityComparer<T>.Default.Equals(value, current), Radio: true);

        return
        [
            Media.IsWorkerFaulted
                ? new("媒体监听已断开 — 点击重连", () => _ = Media.ReconnectWorkerAsync())
                : new(track is null ? "未在播放" : $"♪  {track.Title} — {track.Artist}", Enabled: false),
            TrayIcon.MenuItem.Separator,
            new("置顶面板", () => _island?.TogglePinnedFromMenu(), Checked: _island?.IsLyricsPinned == true),
            new("展开 / 收起歌词", () => _island?.ToggleLyricsPinned(), Checked: _island?.IsLyricsPinned == true, Enabled: s.LyricsEnabled),
            new("锁定鼠标穿透（防误触）", () => Settings.Update(x => x.ClickThroughLocked = !x.ClickThroughLocked), Checked: s.ClickThroughLocked),
            new("拖动调整位置", () => _island?.ArmDragPositioning()),
            TrayIcon.MenuItem.Separator,
            .. BuildTimerMenu(),
            new("本曲歌词", Enabled: songTrack is not null, Children:
            [
                new("提前 200 ms", () => _island?.NudgeCurrentSongOffset(200), Enabled: songTrack is not null),
                new("延后 200 ms", () => _island?.NudgeCurrentSongOffset(-200), Enabled: songTrack is not null),
                new("重置本曲校准", () => { if (songTrack is not null) Settings.Update(x => x.SongLyricCalibrations.Remove(LyricCalibration.Key(songTrack))); }, Enabled: songTrack is not null),
                TrayIcon.MenuItem.Separator,
                new("选择歌词候选 / 手动搜词…", () => OpenSettingsPage(4, "search"), Enabled: songTrack is not null),
                new("重新搜索歌词", () => { if (songTrack is not null) Lyrics.Refresh(songTrack); }, Enabled: songTrack is not null && !Lyrics.HasLocalLyrics(songTrack)),
                new("导入本地歌词…", () => OpenSettingsPage(4, "import"), Enabled: songTrack is not null),
                new("打开歌词设置…", () => OpenSettingsPage(4)),
            ]),
            new("收起样式", Children:
            [
                Radio("封面 + 单行歌词", CollapsedStyle.CoverAndLyric, s.CollapsedStyle, (x, v) => x.CollapsedStyle = v),
                Radio("纯单行歌词", CollapsedStyle.LyricOnly, s.CollapsedStyle, (x, v) => x.CollapsedStyle = v),
                Radio("封面 + 播放控制", CollapsedStyle.CoverAndControls, s.CollapsedStyle, (x, v) => x.CollapsedStyle = v),
            ]),
            new("材质与主题", Children:
            [
                Radio("亚克力", IslandMaterial.Acrylic, s.Material, (x, v) => x.Material = v),
                Radio("毛玻璃", IslandMaterial.Frosted, s.Material, (x, v) => x.Material = v),
                Radio("液态玻璃", IslandMaterial.LiquidGlass, s.Material, (x, v) => x.Material = v),
                Radio("纯色", IslandMaterial.Solid, s.Material, (x, v) => x.Material = v),
                Radio("封面流光", IslandMaterial.AlbumGlow, s.Material, (x, v) => x.Material = v),
                Radio("全透明", IslandMaterial.Transparent, s.Material, (x, v) => x.Material = v),
                TrayIcon.MenuItem.Separator,
                Radio("深色外观", IslandTheme.Dark, s.Theme, (x, v) => x.Theme = v),
                Radio("浅色外观", IslandTheme.Light, s.Theme, (x, v) => x.Theme = v),
            ]),
            new("位置", Children:
            [
                Radio("顶部居中", IslandPosition.TopCenter, s.Position, (x, v) => x.Position = v),
                Radio("左上", IslandPosition.TopLeft, s.Position, (x, v) => x.Position = v),
                Radio("右上", IslandPosition.TopRight, s.Position, (x, v) => x.Position = v),
                Radio("左下", IslandPosition.BottomLeft, s.Position, (x, v) => x.Position = v),
                Radio("底部居中", IslandPosition.BottomCenter, s.Position, (x, v) => x.Position = v),
                Radio("右下", IslandPosition.BottomRight, s.Position, (x, v) => x.Position = v),
            ]),
            TrayIcon.MenuItem.Separator,
            new("隐藏面板（仅保留快捷键）", TogglePanelVisibility),
            new("设置…", OpenSettings),
        ];
    }

    public void OpenSettings() => OpenSettings(about: false);

    public void OpenSettings(bool about) => OpenSettingsPage(about ? 8 : 0, about ? "about" : null);

    public void OpenSettingsPage(int pageIndex, string? action = null)
    {
        try
        {
            if (_settingsWindow is null)
            {
                _settingsWindow = new SettingsWindow(Settings, Hotkeys, Lyrics);
                _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            }
            _settingsWindow.Activate();
            _settingsWindow.BringToFront();
            if (action == "about")
                _settingsWindow.ShowAbout();
            else
                _settingsWindow.ShowPage(pageIndex, action);
        }
        catch (Exception ex)
        {
            Log.Error("Opening settings failed", ex);
            Log.Error(ex.ToString());
        }
    }

    /// <summary>Normal shutdown path, also used when an installed update takes over.</summary>
    public static void QuitForUpdate() => ((App)Current).Quit();

    private void Quit()
    {
        Log.Info("Exiting");
        _activateWait?.Unregister(null);
        _settingsWindow?.Close();
        Hotkeys.Dispose();
        Timer.Dispose();
        Quota.Dispose();
        Settings.Changed -= ApplyPanelVisibility;
        Settings.Changed -= SyncLyricsOptions;
        Settings.Changed -= OnMotionSettingChanged;
        Media.TrackChanged -= UpdateTrayTooltip;
        Media.WorkerFaultChanged -= UpdateTrayTooltip;
        _tray.Dispose();
        Media.Dispose();
        Settings.SaveNow();
        _island?.Shutdown();
        _messageWindow.Dispose();
        try { File.Delete(RunningMarker); } catch { }
        _instanceMutex?.ReleaseMutex();
        Exit();
    }
}
