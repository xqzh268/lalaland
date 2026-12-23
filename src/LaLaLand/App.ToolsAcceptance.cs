#if DEBUG
using System.Reflection;
using System.Text.Json;
using LaLaLand.Controls;
using LaLaLand.Models;
using LaLaLand.Modules;
using LaLaLand.Services;
using LaLaLand.Services.Quota;
using LaLaLand.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace LaLaLand;

// Timer, pomodoro and clock on the real island: who owns the pill, the pages, ticking, alerts and persistence.
public partial class App
{
    private async Task RunToolsAcceptanceAsync()
    {
        var checks = new List<string>();
        var report = new Dictionary<string, object?>();
        IslandWindow? island = null;
        void Check(string name, bool condition)
        {
            if (!condition) throw new InvalidOperationException(name);
            checks.Add(name);
        }
        const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        object? Call(string method, params object?[] args) => typeof(IslandWindow).GetMethod(method, any)!.Invoke(island, args);
        void SetMedia(string property, object? value) => typeof(MediaService).GetProperty(property)!.SetValue(Media, value);
        string Pill() => Field<string>(island!, "_tickerText");
        bool Shown() => Field<bool>(island!, "_isShown");
        IslandState State() => Field<IslandState>(island!, "_state");
        object? Page() => typeof(IslandWindow).GetField("_page", any)!.GetValue(island);
        // Moves the end of the running phase close without waiting for it.
        void EndIn(double seconds)
        {
            Timer.Engine.Restore(Timer.Engine.State with { EndsAt = DateTimeOffset.UtcNow.AddSeconds(seconds) });
            typeof(TimerService).GetMethod("Schedule", any)!.Invoke(Timer, null);
        }

        try
        {
            foreach (Action<SettingsArea> listener in Field<Action<SettingsArea>>(Settings, "Changed").GetInvocationList())
                if (ReferenceEquals(listener.Target, Media)) Settings.Changed -= listener;
            Settings.Changed -= ApplyPanelVisibility;
            Timer.Completed -= OnTimerCompleted;
            string? fallback = null;
            Settings.Update(s => { s.IsIslandVisible = true; s.HideWhenIdle = true; s.LyricsEnabled = false; s.GamePresentation = GamePresentation.Full; });
            island = new IslandWindow(Settings, Media, Lyrics, AppleMusic, Volume) { NoticeFallback = text => fallback = text };
            Field<Grid>(island, "Root").IsHitTestVisible = false; // the pointer may cross the window
            var tabs = Field<StackPanel>(island, "ModuleTabs");
            var ring = Field<RingGauge>(island, "MiniRing");
            var host = Field<Grid>(island, "ModuleHost");
            var music = Field<Grid>(island, "NowPlayingCard");
            await Task.Delay(200);

            Timer.StartCountdown(5);
            Check("switched off, the tools leave no trace", !Timer.Engine.IsActive && !Shown() && tabs.Children.Count == 0 && BuildTimerMenu().Count == 0);

            // ---- timer alone
            Settings.Update(s => s.TimerEnabled = true);
            Check("the timer adds one page button", tabs.Children.Count == 1 && BuildTimerMenu().Count == 1);
            Timer.StartCountdown(5);
            Check("a running timer brings up the hidden island", Shown() && Pill() == "计时 05:00");
            await Task.Delay(1400);
            Check("the pill counts down", Pill() is "计时 04:59" or "计时 04:58");
            Timer.Toggle();
            string paused = Pill();
            await Task.Delay(1200);
            Check("pausing freezes it", paused.EndsWith("已暂停") && Pill() == paused);
            Timer.Toggle();
            await Capture("pill-timer");

            // ---- music has priority
            SetMedia(nameof(MediaService.Track), new TrackInfo("Tools fixture", "LaLaLand", "Acceptance", TimeSpan.FromMinutes(3), "LaLaLand.Acceptance"));
            SetMedia(nameof(MediaService.Duration), TimeSpan.FromMinutes(3));
            SetMedia(nameof(MediaService.IsPlaying), true);
            Call("OnTrackChanged");
            Call("OnPlaybackStateChanged");
            Check("playing music takes the pill, the timer becomes a ring", Pill().StartsWith("Tools fixture") && ring.Visibility == Visibility.Visible && ring.Value > 0.9);
            await Task.Delay(500);
            await Capture("pill-music-ring");
            Call("GoTo", IslandState.Expanded);
            Check("hovering music opens music", Page() is null && music.Visibility == Visibility.Visible);
            await Task.Delay(700);
            await Capture("card-music");
            Call("ShowPage", _timerModule);
            Check("the button opens the timer page", ReferenceEquals(Page(), _timerModule) && music.Visibility == Visibility.Collapsed && host.Children.OfType<TimerCard>().Single().Visibility == Visibility.Visible);
            await Task.Delay(300);
            await Capture("card-running");
            Settings.Update(s => s.LyricsEnabled = true);
            Call("GoTo", IslandState.Full);
            Check("lyrics always return to the music page", Page() is null && State() == IslandState.Full);
            Call("ShowPage", _timerModule);
            Check("opening the timer leaves the lyrics view", State() == IslandState.Expanded);
            Call("GoTo", IslandState.Collapsed);
            SetMedia(nameof(MediaService.IsPlaying), false);
            Call("OnPlaybackStateChanged");
            Check("paused music hands the pill to the timer", Pill().StartsWith("计时") && ring.Visibility == Visibility.Collapsed);

            // ---- the page fits every card width, both themes
            Timer.Stop();
            Timer.StartPomodoro();
            Call("GoTo", IslandState.Expanded);
            Check("hovering the timer opens the timer", ReferenceEquals(Page(), _timerModule));
            foreach (var (width, theme) in new[] { (340.0, IslandTheme.Light), (400.0, IslandTheme.Dark), (600.0, IslandTheme.Dark) })
            {
                Settings.Update(s => { s.ExpandedWidth = width; s.Theme = theme; });
                foreach (bool active in new[] { true, false })
                {
                    if (!active) Timer.Stop();
                    var card = (ModuleCard)host.Children.OfType<TimerCard>().Single();
                    card.UpdateLayout();
                    var overflow = Rows(card).Where(r => r.Width > r.Available + 0.5 || r.Bottom > card.ActualHeight - 4).ToArray();
                    Check($"timer page fits {width} ({(active ? "running" : "idle")}): {string.Join(" ", overflow)}", overflow.Length == 0);
                    await Task.Delay(250); // the button colours fade
                    await Capture($"card-{width}-{(active ? "pomodoro" : "idle")}");
                }
                Timer.StartPomodoro();
            }
            Check("every button of the page has a name", Unnamed(Named(host)) == "" && Named(host).Count() >= 10);
            Settings.Update(s => { s.ExpandedWidth = 400; s.Theme = IslandTheme.Dark; });
            Call("GoTo", IslandState.Collapsed);
            Timer.Stop();

            // ---- finishing
            SetMedia(nameof(MediaService.Track), null);
            Call("OnTrackChanged");
            Check("without timer and music the island hides again", !Shown());
            var completions = new List<TimerCompletion>();
            Timer.Completed += done => { completions.Add(done); island!.Alert(_timerModule, TimerService.Describe(done, Timer.Plan)); };
            Timer.StartCountdown(5);
            EndIn(0.6);
            await Task.Delay(1100);
            Check("the end of a countdown opens the page with a message", completions.Count == 1 && Shown() && State() == IslandState.Expanded &&
                ReferenceEquals(Page(), _timerModule) && Pill() == "计时结束" && fallback is null);
            await Capture("alert");
            await Task.Delay(8800);
            Check("and then leaves", !Shown() && State() == IslandState.Collapsed);

            Timer.StartPomodoro();
            EndIn(0.3);
            await Task.Delay(700);
            Check("a finished focus waits for the break to be started", completions.Count == 2 && Timer.Engine is { IsWaiting: true, State.Phase: TimerPhase.ShortBreak } && Shown());

            // ---- persistence
            var second = new TimerService(_dispatcher, Settings);
            second.Restore();
            Check("the timer survives a restart", second.Engine.State == Timer.Engine.State);
            second.Dispose();

            // ---- quota, answered by a local server
            using var server = new QuotaFixture();
            string? quotaAlert = null;
            Quota.Alert -= OnQuotaAlert;
            Quota.Alert += text => { quotaAlert = text; island!.Alert(_quotaModule, text, open: false); };
            Timer.Stop();
            Settings.Update(s => s.QuotaEnabled = true);
            var relay = new QuotaAccount { Kind = QuotaKind.Relay, Name = "测试中转站", BaseUrl = server.Url };
            Quota.Save(relay, "sk-fixture-secret");
            Quota.Save(new() { Kind = QuotaKind.DeepSeek, Name = "DeepSeek", BaseUrl = server.Url }, "sk-fixture-secret");
            Quota.Save(new() { Kind = QuotaKind.LiteLlm, Name = "没有接口的服务", BaseUrl = server.Url }, "sk-fixture-secret");
            for (int i = 0; i < 50 && Quota.IsBusy; i++) await Task.Delay(100);
            Check("accounts are read", Quota.State(relay).Reading is { Meters.Count: 2 } && Quota.State(Quota.Accounts[1]).Reading is { Balance: 12.34m, Unit: "CNY" } &&
                Quota.State(Quota.Accounts[2]).Error is not null);
            Check("a low allowance is announced", quotaAlert is "测试中转站 5 小时额度剩余 12%");
            string stored = File.ReadAllText(Path.Combine(PanelAcceptanceDirectory!, "quota.json"));
            Check("the key is stored encrypted and never exported", !stored.Contains("sk-fixture") && stored.Contains("ProtectedKey") && !Settings.ExportJson().Contains("ProtectedKey"));
            using (var again = new QuotaService(_dispatcher, Settings))
                Check("accounts survive a restart", again.Accounts.Count == 3 && SecretProtector.Unprotect(again.Accounts[0].ProtectedKey) == "sk-fixture-secret");
            Call("GoTo", IslandState.Expanded);
            Call("ShowPage", _quotaModule);
            await Task.Delay(5000); // the notice ends
            await Capture("card-quota");
            Settings.Update(s => s.Theme = IslandTheme.Light);
            await Task.Delay(700);
            await Capture("card-quota-light");
            // Subscriptions: fixed readings, the real tools are not started.
            Settings.Update(s => s.Theme = IslandTheme.Dark);
            var now = DateTimeOffset.UtcNow;
            var accounts = (List<QuotaAccount>)Quota.Accounts;
            var states = Field<Dictionary<string, QuotaState>>(Quota, "_states");
            void Subscription(QuotaKind kind, string name, params QuotaMeter[] meters)
            {
                var account = new QuotaAccount { Kind = kind, Name = name };
                accounts.Insert(0, account);
                states[account.Id] = meters.Length > 0 ? new(new(meters), null, now, false) : new(null, "等待数据：请用订阅账号在 Claude Code 中发送一条消息", now, false);
            }
            Subscription(QuotaKind.Antigravity, "Gemini", new("5 小时", 0.31, now.AddMinutes(166), Group: "Gemini"), new("每周", 0.56, now.AddHours(113), Group: "Gemini"), new("5 小时", 0, Group: "Claude / GPT"), new("每周", 0, Group: "Claude / GPT"));
            Subscription(QuotaKind.Claude, "Claude", new("5 小时", 0.86, now.AddMinutes(48)), new("每周", 0.97, now.AddDays(2)));
            Subscription(QuotaKind.Codex, "Codex", new("5 小时", 0, now.AddMinutes(207)), new("每周", 0.49, now.AddDays(4)));
            Settings.Update(s => s.ExpandedWidth = 340);
            var quotaCard = host.Children.OfType<QuotaCard>().Single();
            quotaCard.Refresh();
            quotaCard.UpdateLayout();
            await Task.Delay(300);
            var tiles = ((StackPanel)((ScrollViewer)quotaCard.Children[1]).Content).Children.OfType<Grid>().First().Children.OfType<StackPanel>().ToArray();
            Check("the three subscriptions share one row of rings, unused families stay hidden", tiles.Length == 3 &&
                tiles.All(t => t.Children.OfType<Grid>().Single().Children.OfType<RingGauge>().Count() == 2 && !t.Children.OfType<TextBlock>().Any(l => l.IsTextTrimmed)));
            await Capture("card-subscriptions-340");
            Settings.Update(s => s.ExpandedWidth = 400);
            states[accounts[1].Id] = new(null, "等待数据：请用订阅账号在 Claude Code 中发送一条消息", now, false);
            quotaCard.Refresh();
            await Task.Delay(300);
            await Capture("card-subscriptions");
            Check("the test never sees the real Claude Code settings", Quota.Claude.SettingsPath.StartsWith(PanelAcceptanceDirectory!));
            Settings.Update(s => { s.Theme = IslandTheme.Dark; s.Material = IslandMaterial.Transparent; s.QuotaRingAccount = relay.Id; });
            await Task.Delay(300);
            await Capture("card-transparent");
            SetMedia(nameof(MediaService.Track), new TrackInfo("Transparent 透明", "LaLaLand", "Acceptance", TimeSpan.FromMinutes(3), "LaLaLand.Acceptance"));
            SetMedia(nameof(MediaService.IsPlaying), true);
            Call("OnTrackChanged");
            Call("OnPlaybackStateChanged");
            Call("SetPinned", false);
            Call("GoTo", IslandState.Collapsed);
            Check("the chosen account owns the ring", ring.Visibility == Visibility.Visible && Math.Abs(ring.Value - 0.12) < 0.001);
            Timer.StartCountdown(5);
            Check("a timer takes the ring over", ring.Value > 0.9);
            Timer.Stop();
            await Task.Delay(700);
            await Capture("pill-transparent");
            Check("nothing is painted behind a transparent island", Field<Microsoft.UI.Xaml.Shapes.Rectangle>(island, "BaseFill").Visibility == Visibility.Collapsed &&
                Field<Microsoft.UI.Xaml.Shapes.Rectangle>(island, "Tint").Opacity == 0 && !Field<Interop.IslandBackdrop>(island, "_backdrop").BlurEnabled);
            Settings.Update(s => { s.Material = IslandMaterial.Acrylic; s.QuotaEnabled = false; });
            Check("switched off, the quota leaves", ring.Visibility == Visibility.Collapsed && !Field<Microsoft.UI.Dispatching.DispatcherQueueTimer>(Quota, "_timer").IsRunning);
            SetMedia(nameof(MediaService.IsPlaying), false);
            SetMedia(nameof(MediaService.Track), null);
            Call("OnTrackChanged");
            Call("OnPlaybackStateChanged");

            // ---- clock
            Settings.Update(s => s.TimerEnabled = false);
            Check("switching the timer off stops it", !Timer.Engine.IsActive && tabs.Children.Count == 0);
            Settings.Update(s => s.ShowIdleClock = true);
            await Task.Delay(6000); // the last notice and alert run out
            Check("the clock fills the idle island", Shown() && Pill().StartsWith(DateTime.Now.ToString("H:mm")));
            await Capture("pill-clock");

            island.Shutdown();
            Check("a closed island no longer listens to modules", Field<Action?>(_timerModule, "Changed")?.GetInvocationList().All(d => !ReferenceEquals(d.Target, island)) ?? true);
            island.Alert(_timerModule, "late");
            island = null;
            report["passed"] = true;
        }
        catch (Exception ex) { report["passed"] = false; report["error"] = ex.ToString(); }
        finally
        {
            island?.Shutdown();
            report["checks"] = checks;
            File.WriteAllText(Path.Combine(PanelAcceptanceDirectory!, "tools-acceptance.json"),
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Quit();
        }

        async Task Capture(string name)
        {
            var target = new RenderTargetBitmap();
            await target.RenderAsync(Field<Grid>(island!, "Root"));
            var pixels = (await target.GetPixelsAsync()).ToArray();
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)target.PixelWidth, (uint)target.PixelHeight, 96, 96, pixels);
            await encoder.FlushAsync();
            using var file = File.Create(Path.Combine(PanelAcceptanceDirectory!, name + ".png"));
            await stream.AsStreamForRead().CopyToAsync(file);
        }
    }

    /// <summary>Answers like a sub2api relay and DeepSeek; anything else is 404.</summary>
    private sealed class QuotaFixture : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);

        public QuotaFixture()
        {
            _listener.Start();
            Url = "http://127.0.0.1:" + ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                try { while (true) _ = AnswerAsync(await _listener.AcceptTcpClientAsync()); }
                catch (Exception ex) when (ex is ObjectDisposedException or System.Net.Sockets.SocketException) { }
            });
        }

        public string Url { get; }

        private static async Task AnswerAsync(System.Net.Sockets.TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                string request = await reader.ReadLineAsync() ?? "";
                bool authorized = false;
                while (await reader.ReadLineAsync() is { Length: > 0 } header)
                    authorized |= header == "Authorization: Bearer sk-fixture-secret";
                string? body = !authorized ? null
                    : request.Contains(" /v1/usage ") ? "{\"mode\":\"quota_limited\",\"isValid\":true,\"rate_limits\":[{\"window\":\"5h\",\"limit\":100,\"used\":88,\"reset_at\":\"" +
                        DateTimeOffset.UtcNow.AddMinutes(135).ToString("O") + "\"},{\"window\":\"7d\",\"limit\":100,\"used\":40}]}"
                    : request.Contains(" /user/balance ") ? "{\"is_available\":true,\"balance_infos\":[{\"currency\":\"CNY\",\"total_balance\":\"12.34\"}]}" : null;
                var bytes = System.Text.Encoding.UTF8.GetBytes(body ?? "{}");
                var head = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {(body is null ? "404 Not Found" : "200 OK")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head);
                await stream.WriteAsync(bytes);
            }
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>Button rows of a module page with the space their column offers.</summary>
    private static IEnumerable<(double Width, double Available, double Bottom)> Rows(ModuleCard card)
    {
        var body = (Grid)card.Children[1];
        double available = body.ColumnDefinitions[1].ActualWidth;
        foreach (var column in body.Children.OfType<StackPanel>().Where(p => p.Visibility == Visibility.Visible))
            foreach (var row in column.Children.OfType<StackPanel>())
            {
                double width = row.Children.OfType<FrameworkElement>().Sum(b => b.Width) + row.Spacing * (row.Children.Count - 1);
                double bottom = row.TransformToVisual(card).TransformPoint(new Windows.Foundation.Point(0, row.ActualHeight)).Y;
                yield return (width, available, bottom);
            }
    }
}
#endif
