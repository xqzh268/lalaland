#if DEBUG

using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using LaLaLand.Controls;
using LaLaLand.Interop;
using LaLaLand.Models;
using LaLaLand.Services;
using LaLaLand.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace LaLaLand;

// Partial settings refresh, reduced motion, notices and accessible names, checked on the real windows.
public partial class App
{
    [DllImport("user32.dll")]
    private static extern int GetWindowRgnBox(IntPtr hwnd, out Native.RECT rect);

    private async Task RunExperienceAcceptanceAsync()
    {
        var checks = new List<string>();
        var report = new Dictionary<string, object?>();
        SettingsWindow? window = null;
        IslandWindow? island = null;
        void Check(string name, bool condition)
        {
            if (!condition) throw new InvalidOperationException(name);
            checks.Add(name);
        }
        object? Call(string method, params object?[] args) => typeof(IslandWindow)
            .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!.Invoke(island, args);
        void SetMedia(string property, object? value) => typeof(MediaService).GetProperty(property)!.SetValue(Media, value);

        try
        {
            // Only the window under test may react: no second island, no real player.
            foreach (Action<SettingsArea> listener in Field<Action<SettingsArea>>(Settings, "Changed").GetInvocationList())
                if (ReferenceEquals(listener.Target, Media)) Settings.Changed -= listener;
            Settings.Changed -= ApplyPanelVisibility;
            Settings.Update(s => { s.IsIslandVisible = true; s.HideWhenIdle = false; s.Motion = MotionPreference.Reduced;
                s.GamePresentation = GamePresentation.Full; // whatever full-screen window happens to be in front
                s.EnableNeteaseLyrics = s.EnableQqMusicLyrics = s.EnableLrclibLyrics = s.EnableKugouLyrics = false; }); // stay offline
            Check("the motion setting reaches the animation helpers", Anim.Reduced);

            island = new IslandWindow(Settings, Media, Lyrics, AppleMusic, Volume) { NoticeFallback = text => report["fallback"] = text };
            Field<Grid>(island, "Root").IsHitTestVisible = false; // the pointer may cross the window while this runs
            var track = new TrackInfo("Experience fixture", "LaLaLand", "Acceptance", TimeSpan.FromMinutes(3), "LaLaLand.Acceptance");
            SetMedia(nameof(MediaService.Track), track);
            SetMedia(nameof(MediaService.Duration), track.Duration);
            var lyrics = LrcParser.Parse("[00:00.00]Cheap Hotel，烟花易冷 this first line is long enough to wrap in the pill\n[00:10.00]日本語\n[00:20.00]third",
                "[00:00.00]测试中文译文\n[00:10.00]中文翻译\n[00:20.00]第三句", "experience-fixture");
            typeof(IslandWindow).GetField("_lyrics", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(island, lyrics);
            Call("ShowLyricsContent");
            Call("SyncLyrics");
            await Task.Delay(300);

            // ---- every setting: the partial refresh must leave the window exactly as a complete one would
            var samples = new Dictionary<string, object?>
            {
                [nameof(AppSettings.Position)] = IslandPosition.BottomRight, [nameof(AppSettings.DisplayIndex)] = 0,
                [nameof(AppSettings.OffsetX)] = 40.0, [nameof(AppSettings.OffsetY)] = 90.0,
                [nameof(AppSettings.CornerRadius)] = 8.0, [nameof(AppSettings.Scale)] = 1.3,
                [nameof(AppSettings.CollapsedWidth)] = 240.0, [nameof(AppSettings.ExpandedWidth)] = 560.0,
                [nameof(AppSettings.LyricsPanelHeight)] = 400.0,
                [nameof(AppSettings.Material)] = IslandMaterial.Solid, [nameof(AppSettings.Theme)] = IslandTheme.Light,
                [nameof(AppSettings.SolidColor)] = "#FFFFFFFF", [nameof(AppSettings.BackdropDim)] = 0.8,
                [nameof(AppSettings.CollapsedStyle)] = CollapsedStyle.LyricOnly, [nameof(AppSettings.ShowVisualizer)] = false,
                [nameof(AppSettings.FitCollapsedToLyrics)] = false, [nameof(AppSettings.CollapsedTwoLineLyrics)] = false,
                [nameof(AppSettings.CollapsedShowTranslation)] = true, [nameof(AppSettings.LyricFlowAroundCover)] = false,
                [nameof(AppSettings.WordSweep)] = false, [nameof(AppSettings.LyricFontFamily)] = "Arial",
                [nameof(AppSettings.LyricChineseFontFamily)] = "SimSun", [nameof(AppSettings.LyricEnglishFontFamily)] = "Arial",
                [nameof(AppSettings.LyricFontSize)] = 26.0, [nameof(AppSettings.ShowTranslation)] = false,
                [nameof(AppSettings.ShowRomaji)] = true, [nameof(AppSettings.LyricOffsetMs)] = 10500,
                [nameof(AppSettings.SongLyricCalibrations)] = new Dictionary<string, LyricCalibration> { [LyricCalibration.Key(track)] = new(20500, 1) },
                [nameof(AppSettings.LyricFontColor)] = "#123456", [nameof(AppSettings.LyricColorMode)] = LyricColorMode.Custom,
                [nameof(AppSettings.LyricGradientStrength)] = 0.2, [nameof(AppSettings.LyricOpacity)] = 0.4,
                [nameof(AppSettings.DropletEffect)] = false, [nameof(AppSettings.Motion)] = MotionPreference.Full,
                [nameof(AppSettings.HideWhenIdle)] = true, [nameof(AppSettings.TopmostGuard)] = false,
                [nameof(AppSettings.YieldToExclusiveFullscreen)] = false, [nameof(AppSettings.GamePresentation)] = GamePresentation.Optimized,
                [nameof(AppSettings.ClickThroughLocked)] = true,
                [nameof(AppSettings.QuotaEnabled)] = true, [nameof(AppSettings.QuotaRefreshMinutes)] = 30, [nameof(AppSettings.QuotaRingAccount)] = "none",
                [nameof(AppSettings.TimerEnabled)] = true, [nameof(AppSettings.ShowIdleClock)] = true,
                [nameof(AppSettings.PomodoroFocusMinutes)] = 50, [nameof(AppSettings.PomodoroShortBreakMinutes)] = 9,
                [nameof(AppSettings.PomodoroLongBreakMinutes)] = 30, [nameof(AppSettings.PomodoroRounds)] = 2,
                [nameof(AppSettings.LyricsEnabled)] = false, // last: it replaces the fixture's lyrics
            };
            const SettingsArea elsewhere = SettingsArea.LyricSources | SettingsArea.PlayerSource | SettingsArea.Hotkeys | SettingsArea.OnDemand;
            var missing = SettingsTracker.Fields.Where(f => f.Area != SettingsArea.None && (f.Area & elsewhere) == 0 &&
                f.Name != nameof(AppSettings.IsIslandVisible)).Select(f => f.Name).Except(samples.Keys).ToArray();
            Check("every setting the island shows has a sample: " + string.Join(",", missing), missing.Length == 0);

            // Dependencies such as the solid colour only show together with another setting.
            var companions = new Dictionary<string, Action<AppSettings>>
            {
                [nameof(AppSettings.SolidColor)] = s => s.Material = IslandMaterial.Solid,
                [nameof(AppSettings.LyricFontColor)] = s => s.LyricColorMode = LyricColorMode.Custom,
                [nameof(AppSettings.LyricFontFamily)] = s => s.LyricChineseFontFamily = s.LyricEnglishFontFamily = null,
            };
            var before = new AppSettings();
            before.CopyFrom(Settings.Current);
            int compared = 0;
            var differences = new List<string>();
            foreach (var state in new[] { IslandState.Collapsed, IslandState.Full })
            {
                Call("SetPinned", state == IslandState.Full);
                Call("GoTo", state);
                await Task.Delay(650);
                await Compare($"{state}: transparent", s => s.Material = IslandMaterial.Transparent);
                await Compare($"{state}: transparent restored", s => s.CopyFrom(before));
                foreach (var (name, value) in samples)
                {
                    if (name == nameof(AppSettings.LyricsEnabled) && state == IslandState.Collapsed) continue;
                    companions.GetValueOrDefault(name)?.Invoke(Settings.Current);
                    Settings.Update(_ => { });
                    Call("SetPinned", state == IslandState.Full);
                    bool moves = Field<IslandState>(island, "_state") != state;
                    Call("GoTo", state);
                    if (moves) await Task.Delay(650); // the hit region settles after the animation
                    await Compare($"{state}: {name} changed", s => typeof(AppSettings).GetProperty(name)!.SetValue(s, value));
                    if (name != nameof(AppSettings.LyricsEnabled))
                        await Compare($"{state}: {name} restored", s => s.CopyFrom(before));
                }
            }
            report["comparedChanges"] = compared;
            report["differences"] = differences;
            Check("partial refreshes match complete ones", differences.Count == 0);
            Settings.Current.CopyFrom(before);
            Settings.Update(_ => { });
            await Task.Delay(700); // the (offline) lookup after switching lyrics back on

            async Task Compare(string name, Action<AppSettings> change)
            {
                Settings.Update(change);
                await Task.Delay(name.Contains(nameof(AppSettings.ClickThroughLocked)) ? 600 : 50); // collapsing shrinks the hit region afterwards
                var partial = Dump(island!);
                Call("ApplySettings", SettingsArea.All);
                await Task.Delay(50);
                var full = Dump(island!);
                var difference = partial.Zip(full).Where(p => p.First != p.Second).Select(p => $"{p.First}  →  {p.Second}").Take(4).ToArray();
                if (difference.Length > 0 || partial.Count != full.Count)
                    differences.Add($"{name} ({partial.Count}/{full.Count}): {string.Join(" | ", difference)}");
                compared++;
            }

            // ---- and settings the island does not show must not touch it
            Call("SetPinned", false);
            Call("GoTo", IslandState.Collapsed);
            bool flip = Field<bool>(island, "_tickerFlip");
            Settings.Update(s => { s.HoverExpandDelayMs = 300; s.VolumeStep = 0.1; s.AutoCheckUpdates = false; s.EnableKugouLyrics = true; });
            Settings.Update(s => s.VolumeStep = 0.1);
            Check("unrelated settings do not rebuild the pill", flip == Field<bool>(island, "_tickerFlip"));
            Check("lyric sources still reach the lyric service", Lyrics.Options.Kugou);

            // ---- reduced motion
            var shape = Field<Dictionary<string, double>>(island, "_shapeTarget");
            SetMedia(nameof(MediaService.IsPlaying), true);
            Call("OnPlaybackStateChanged");
            Call("SetPinned", true); // or it collapses again by itself
            Call("GoTo", IslandState.Full);
            await Task.Delay(400);
            Check("reduced motion reaches the full size at once", Math.Abs(shape["H"] - (double)typeof(IslandWindow)
                .GetProperty("FullHeight", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(island)!) < 0.5);
            Check("reduced motion keeps the record still and stops audio analysis", Field<double>(island, "_spinAngle") == 0 &&
                !Field<AudioAnalyzer>(island, "_analyzer").IsRunning);
            Settings.Update(s => s.Motion = MotionPreference.Full);
            await Task.Delay(400);
            Check("full motion resumes immediately", !Anim.Reduced && Field<double>(island, "_spinAngle") > 0);
            Settings.Update(s => s.Motion = MotionPreference.System);
            Check("the default follows Windows", Anim.Reduced == !Native.AreSystemAnimationsEnabled());
            report["windowsAnimations"] = Native.AreSystemAnimationsEnabled();
            SetMedia(nameof(MediaService.IsPlaying), false);
            Call("OnPlaybackStateChanged");
            Call("SetPinned", false);
            Call("GoTo", IslandState.Collapsed);

            // ---- notices
            var source = Field<TextBlock>(island, "SourceText");
            string normal = source.Text;
            await island.ToggleFavoriteAsync(); // the fixture's player has no known favourite button: nothing is clicked
            Check("an unsupported favourite says so in both sizes", Field<string>(island, "_tickerText") == FavoriteService.UnsupportedMessage &&
                source.Text == FavoriteService.UnsupportedMessage);
            string failed = FavoriteService.FailedMessage("AppleMusic"); // the longest player name
            Call("GoTo", IslandState.Expanded);
            Call("ShowNotice", failed);
            await Task.Delay(200);
            Check("the notice fits the card", source.ActualWidth > 0 && !source.IsTextTrimmed);
            Call("GoTo", IslandState.Collapsed);
            await Task.Delay(2300);
            Check("a newer notice replaces the previous one", Field<string>(island, "_tickerText") == failed && failed.Contains("Apple Music"));
            await Task.Delay(2200);
            Check("the notice disappears by itself", Field<string>(island, "_tickerText") != failed && source.Text == normal && source.Opacity < 0.5);
            Check("a visible island needs no tray notification", !report.ContainsKey("fallback"));

            // ---- update announcement (without posting a real Windows notification)
            Settings.Current.NotifiedUpdateVersion = "99.0.0";
            AnnounceUpdate("99.0.0");
            Check("a version is announced only once", Field<Action?>(_tray, "_balloonClick") is null);
            bool clicked = false;
            typeof(TrayIcon).GetField("_balloonClick", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(_tray, (Action)(() => clicked = true));
            Native.PostMessage(_messageWindow.Handle, MessageWindow.TrayCallbackMessage, IntPtr.Zero, (IntPtr)Native.NIN_BALLOONUSERCLICK);
            await Task.Delay(200);
            Check("clicking the notification runs its action", clicked);

            // ---- accessible names
            var islandNames = Named(Field<Grid>(island, "Root")).ToArray();
            Check("every island button has a name: " + Unnamed(islandNames), islandNames.Length >= 15 && Unnamed(islandNames) == "");
            var ticker = FrameworkElementAutomationPeer.CreatePeerForElement(Field<SweepText>(island, "_currentTicker"));
            Check("the lyric is read once, as one text", ticker.GetName() == Field<string>(island, "_tickerText") && ticker.GetChildren() is null or { Count: 0 });
            var bar = new ScrubBar();
            double committed = -1;
            bar.Committed += v => committed = v;
            var range = (IRangeValueProvider)FrameworkElementAutomationPeer.CreatePeerForElement(bar).GetPattern(PatternInterface.RangeValue);
            range.SetValue(40);
            Check("bars can be read and set by assistive tools", range.Value == 40 && Math.Abs(committed - 0.4) < 1e-9);
            bar.IsHitTestVisible = false;
            range.SetValue(90);
            Check("an unavailable bar is read-only", range.IsReadOnly && range.Value == 40);

            window = new SettingsWindow(Settings, Hotkeys, Lyrics);
            window.Activate();
            var settingsNames = new List<(string Type, string Name)>();
            for (int page = 0; page <= 8; page++)
            {
                window.ShowPage(page);
                await Task.Delay(150);
                settingsNames.AddRange(Named(Field<ScrollViewer>(window, "Page" + page)));
            }
            report["settingsNames"] = settingsNames.Select(n => $"{n.Type}: {n.Name}").ToArray();
            Check("every settings control has a name: " + Unnamed(settingsNames), settingsNames.Count > 50 && Unnamed(settingsNames) == "");
            var motionBox = Field<ComboBox>(window, "MotionBox");
            motionBox.SelectedIndex = 2;
            Check("the settings page changes the motion preference", Settings.Current.Motion == MotionPreference.Reduced && Anim.Reduced);
            Settings.Update(s => s.Motion = MotionPreference.Full);
            Check("the settings page follows outside changes", motionBox.SelectedIndex == 1);

            var hidden = island;
            hidden.Shutdown();
            typeof(IslandWindow).GetMethod("ShowNotice", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(hidden, [failed]);
            Check("a hidden island hands its notice to the tray", report.GetValueOrDefault("fallback") as string == failed);
            island = null;
            report["passed"] = true;
        }
        catch (Exception ex) { report["passed"] = false; report["error"] = ex.ToString(); }
        finally
        {
            island?.Shutdown();
            window?.Close();
            report["checks"] = checks;
            File.WriteAllText(System.IO.Path.Combine(PanelAcceptanceDirectory!, "experience-acceptance.json"),
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Quit();
        }
    }

    private static string Unnamed(IEnumerable<(string Type, string Name)> controls) =>
        string.Join(",", controls.Where(c => string.IsNullOrWhiteSpace(c.Name)).Select(c => c.Type));

    /// <summary>Controls below <paramref name="root"/> as assistive tools see them, without the parts of their templates.</summary>
    private static IEnumerable<(string Type, string Name)> Named(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or ToggleSwitch or Slider or ComboBox or TextBox or NumberBox or ScrubBar)
            {
                var element = (FrameworkElement)child;
                yield return ($"{element.GetType().Name} {element.Name}", FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName() ??
                    // No peer while collapsed: the explicit name, or the button's own text.
                    (Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(element) is { Length: > 0 } name ? name : (element as ContentControl)?.Content as string ?? ""));
            }
            else
            {
                foreach (var item in Named(child)) yield return item;
            }
        }
    }

    /// <summary>Everything visible about the island: element layout and colours, window bounds, hit region, shape targets.</summary>
    private static List<string> Dump(IslandWindow island)
    {
        var lines = new List<string>();
        var root = Field<Grid>(island, "Root");
        root.UpdateLayout();
        var accent = Field<SolidColorBrush>(island, "_accentBrush"); // animated
        // The two ticker slots swap roles on every refresh (and the invisible one still widens their host); the current
        // one is described below.
        var slots = new object[] { Field<StackPanel>(island, "TickerSlotA"), Field<StackPanel>(island, "TickerSlotB") };
        Walk(root, "");

        var ticker = Field<SweepText>(island, "_currentTicker");
        lines.Add(F($"ticker {ticker.Text} {ticker.Width} {ticker.Height} {ticker.HorizontalAlignment} {ticker.IsSweeping}"));
        lines.Add("sub " + Field<string?>(island, "_tickerSubText"));
        var hwnd = Field<IntPtr>(island, "_hwnd");
        Native.GetWindowRect(hwnd, out var bounds);
        GetWindowRgnBox(hwnd, out var region);
        lines.Add($"window {bounds.Left},{bounds.Top},{bounds.Right},{bounds.Bottom} style {Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE)} shown {Field<bool>(island, "_isShown")}");
        lines.Add($"region {region.Left},{region.Top},{region.Right},{region.Bottom}");
        lines.Add($"state {Field<IslandState>(island, "_state")} line {Field<int>(island, "_lyricIndex")}");
        foreach (var (key, value) in Field<Dictionary<string, double>>(island, "_shapeTarget")) lines.Add(F($"shape {key} {value}"));
        var backdrop = Field<IslandBackdrop>(island, "_backdrop");
        foreach (var (key, value) in Field<Dictionary<string, float>>(backdrop, "_values")) lines.Add(F($"backdrop {key} {value}"));
        lines.Add($"blur {backdrop.BlurEnabled}");
        return lines;

        void Walk(DependencyObject node, string path)
        {
            if (slots.Contains(node)) return;
            if (node is FrameworkElement e)
            {
                string name = path + "/" + (e.Name.Length > 0 ? e.Name : e.GetType().Name);
                string ink = node switch
                {
                    Shape s => Ink(s.Fill),
                    TextBlock t => $"{Ink(t.Foreground)} {t.FontSize} {t.FontFamily.Source} '{t.Text}'",
                    IconElement icon => Ink(icon.Foreground),
                    Border b => Ink(b.Background) + b.CornerRadius,
                    Control c => Ink(c.Foreground) + Ink(c.Background),
                    _ => "",
                };
                lines.Add(F($"{name} {e.Visibility} {(e.Name == "TickerHost" ? "" : F($"{e.ActualWidth:0.#}x{e.ActualHeight:0.#}"))} {e.Margin} {e.Opacity:0.###} {e.HorizontalAlignment} {e.VerticalAlignment} r{Grid.GetRow(e)} c{Grid.GetColumn(e)} {e.Translation} {e.RequestedTheme} {ink}"));
                path = name;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                Walk(VisualTreeHelper.GetChild(node, i), $"{path}[{i}]");
        }

        string Ink(Brush? brush) => brush switch
        {
            _ when ReferenceEquals(brush, accent) => "accent",
            SolidColorBrush solid => F($"{solid.Color} {solid.Opacity:0.###}"),
            GradientBrush gradient => string.Join(",", gradient.GradientStops.Select(s => s.Color)) + F($"{gradient.Opacity:0.###}"),
            null => "-",
            _ => brush.GetType().Name,
        };
        static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
    }
}
#endif
