using System.Text.Json;
using LaLaLand.Models;
using LaLaLand.Services;

internal static class Program
{
    private const string Spotify = "Spotify.exe";
    private const string SpotifyStore = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify";
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "LaLaLand-Settings-Tests", Guid.NewGuid().ToString("N"));

    private static void Check(bool passed, string reason) { if (!passed) throw new InvalidOperationException(reason); }
    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.0015;
    private static Task Sync(Action action) { action(); return Task.CompletedTask; }

    private static async Task<int> Main()
    {
        var tests = new (string Name, Func<Task> Run)[]
        {
            // ---------------------------------------------------------------- player keys
            ("store and desktop editions share one key", () => Sync(() => {
                (string AppId, string Key)[] cases =
                [
                    ("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "applemusic"),
                    (Spotify, "spotify"), (SpotifyStore, "spotify"),
                    ("cloudmusic.exe", "netease"), (@"C:\Program Files\Netease\CloudMusic\cloudmusic.exe", "netease"),
                    ("QQMusic.exe", "qqmusic"), ("903DB504.QQMusicforWindows10_abc!App", "qqmusic"),
                    ("KuGou.exe", "kugou"), ("KGMusic", "kugou"), ("TencentMusic.KuGou_abc!App", "kugou"),
                ];
                foreach (var (appId, key) in cases)
                    Check(PlayerKey.From(appId) == key, $"{appId} mapped to {PlayerKey.From(appId)}");
            })),
            ("other apps get a normalized name and never a path", () => Sync(() => {
                Check(PlayerKey.From(@"C:\Users\someone\Apps\Foo Player.EXE") == "foo player", "path was not reduced");
                Check(PlayerKey.From("{6D809377-6AF0-444B-8957-A3773F02200E}/foobar2000/foobar2000.exe") == "foobar2000", "known-folder id");
                Check(PlayerKey.From("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic") == "microsoft.zunemusic", "package name");
                Check(PlayerKey.From("Chrome") == "chrome" && PlayerKey.From("chrome.exe") == "chrome", "exe suffix");
                Check(PlayerKey.From(@"C:\Users\spotify\player.exe") == "player", "a folder name matched a vendor");
                Check(PlayerKey.From(null) is null && PlayerKey.From("  ") is null, "empty id");
            })),

            // ---------------------------------------------------------------- volume decisions
            ("decision table", () => Sync(() => {
                var d = PlayerVolumeController.Decide;
                Check(d(null, 1f, 0.4f, false) == SessionVolumeAction.Restore, "new session");
                Check(d(null, 0.4f, 0.4f, false) == SessionVolumeAction.Keep, "already at the memory");
                Check(d(null, 0.7f, null, false) == SessionVolumeAction.Keep, "no memory is never written");
                Check(d(null, 0f, 0.4f, false) == SessionVolumeAction.Keep, "silent session was unmuted");
                Check(d(null, 1f, 0.4f, true) == SessionVolumeAction.Mute, "mute lost on a new session");
                Check(d(0.4f, 0.6f, 0.4f, false) == SessionVolumeAction.Adopt, "outside change");
                Check(d(0.4f, 0.4f, 0.9f, false) == SessionVolumeAction.Keep, "unchanged session");
                Check(d(0.4f, 0f, 0.4f, false) == SessionVolumeAction.Keep, "zero adopted");
            })),
            ("a player without memory is only read", () => Sync(() => {
                var f = new Fixture();
                var s = new FakeSession("a", 0.4f);
                Check(Near(f.Get(s)!.Value.Level, 0.4), "level");
                Check(s.Writes == 0 && Near(f.Memory["spotify"], 0.4), "player written or level not recorded");
                Check(f.TakeChanged(), "memory change not reported");
                f.Get(s);
                Check(!f.TakeChanged(), "unchanged read asks for a save");
            })),
            ("the memory is restored once, then mixer changes are adopted", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.4 } };
                var s = new FakeSession("a", 1f);
                Check(Near(f.Get(s)!.Value.Level, 0.4) && s.Writes == 1, "not restored");
                s.SetExternally(0.8f);
                Check(Near(f.Get(s)!.Value.Level, 0.8) && s.Writes == 1, "mixer change was overwritten");
                Check(Near(f.Memory["spotify"], 0.8), "mixer change not remembered");
            })),
            ("a restarted player or new device session gets the memory", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.4 } };
                var first = new FakeSession("pid1", 0.4f);
                f.Get(first);
                var second = new FakeSession("pid2", 1f);
                f.Get(second);
                Check(Near(second.Level, 0.4) && second.Writes == 1, "restart not restored");
                second.SetExternally(0.6f);
                var device = new FakeSession("device2", 1f);
                f.Get(second, device);
                Check(Near(device.Level, 0.6) && second.Writes == 1, "new session should follow the change just adopted");
            })),
            ("a session that expired or vanished counts as new again", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.4 } };
                var a = new FakeSession("a", 0.4f);
                var b = new FakeSession("b", 0.4f);
                f.Get(a);
                a.IsExpired = true;
                f.Get(a, b);
                f.Set([a, b], 0.7f);
                a.IsExpired = false;
                a.SetExternally(1f);
                f.Get(a, b);
                Check(Near(a.Level, 0.7) && Near(f.Memory["spotify"], 0.7), "reactivated session not restored");
                f.Get();
                b.SetExternally(1f);
                f.Get(b);
                Check(Near(b.Level, 0.7), "returning session not restored");
            })),
            ("a change in any of several sessions is adopted without syncing back", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.5 } };
                var a = new FakeSession("a", 0.5f);
                var b = new FakeSession("b", 0.5f);
                f.Get(a, b);
                b.SetExternally(0.2f);
                Check(Near(f.Get(a, b)!.Value.Level, 0.2), "second session ignored");
                Check(Near(f.Get(a, b)!.Value.Level, 0.2) && Near(f.Memory["spotify"], 0.2), "stale session flipped the memory back");
                Check(a.Writes == 0 && b.Writes == 0, "sessions were written");
            })),
            ("app adjustments drive all sessions and the memory", () => Sync(() => {
                var f = new Fixture();
                var a = new FakeSession("a", 0.5f);
                var b = new FakeSession("b", 0.9f);
                f.Set([a, b], 0.3f);
                Check(Near(a.Level, 0.3) && Near(b.Level, 0.3) && Near(f.Memory["spotify"], 0.3), "set");
                f.Step([a, b], 0.05f);
                Check(Near(a.Level, 0.35) && Near(f.Memory["spotify"], 0.35), "step");
            })),
            ("an unseen session is restored before a step", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.4 } };
                var s = new FakeSession("a", 1f);
                Check(Near(f.Step([s], 0.05f)!.Value.Level, 0.45), "stepped from the unrestored level");
            })),
            ("players have separate memories and editions share one", () => Sync(() => {
                var f = new Fixture();
                f.Set([new FakeSession("s", 1f)], 0.3f);
                f.Controller.Set("cloudmusic.exe", [new FakeSession("n", 1f)], f.Memory, 0.8f);
                Check(Near(f.Memory["spotify"], 0.3) && Near(f.Memory["netease"], 0.8), "shared value");
                var store = new FakeSession("store", 1f);
                f.Controller.Get(SpotifyStore, [store], f.Memory);
                Check(Near(store.Level, 0.3), "store edition lost the memory");
            })),
            ("mute never stores zero and survives a new session", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.4 } };
                var s = new FakeSession("a", 0.4f);
                var muted = f.Mute(s)!.Value;
                Check(muted.Muted && s.Level == 0 && Near(f.Memory["spotify"], 0.4), "mute");
                Check(f.Get(s)!.Value.Muted, "read unmuted it");
                var device = new FakeSession("b", 1f);
                Check(f.Get(device)!.Value.Muted && device.Level == 0, "new session unmuted the player");
                var again = f.Mute(device)!.Value;
                Check(!again.Muted && Near(device.Level, 0.4) && Near(f.Memory["spotify"], 0.4), "unmute");
            })),
            ("a session found silent is left silent", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.4 } };
                var s = new FakeSession("a", 0f);
                f.Get(s);
                Check(s.Level == 0 && s.Writes == 0 && Near(f.Memory["spotify"], 0.4), "restore unmuted a silent session");
                Check(Near(f.Mute(s)!.Value.Level, 0.4) && Near(s.Level, 0.4), "mute button should bring the memory back");
            })),
            ("stepping or sliding to zero keeps the memory", () => Sync(() => {
                var f = new Fixture();
                var s = new FakeSession("a", 0.05f);
                f.Step([s], -0.1f);
                Check(s.Level == 0 && Near(f.Memory["spotify"], 0.05), "step to zero stored");
                var device = new FakeSession("b", 1f);
                f.Get(device);
                Check(device.Level == 0, "new session made a silenced player audible");
                f.Set([device], 0f);
                Check(Near(f.Memory["spotify"], 0.05), "slider zero stored");
            })),
            ("unmuting in the mixer is adopted", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.4 } };
                var s = new FakeSession("a", 0.4f);
                f.Mute(s);
                s.SetExternally(0.6f);
                var state = f.Get(s)!.Value;
                Check(!state.Muted && Near(state.Level, 0.6) && Near(f.Memory["spotify"], 0.6), "outside unmute");
                var next = new FakeSession("b", 1f);
                f.Get(s, next);
                Check(Near(next.Level, 0.6), "new session was still muted");
            })),
            ("no sessions changes nothing", () => Sync(() => {
                var f = new Fixture { Memory = { ["spotify"] = 0.4 } };
                Check(f.Get() is null && f.Set([], 1f) is null && f.Mute() is null, "state without sessions");
                Check(Near(f.Memory["spotify"], 0.4), "memory changed");
            })),

            // ---------------------------------------------------------------- hidden-panel key repeat
            ("repeated steps merge into one operation at a time", async () => {
                var steps = new StepCoalescer();
                var lookup = new TaskCompletionSource<int>();
                var applied = new List<float>();
                var gate = new TaskCompletionSource();
                int lookups = 0;
                Task<int> Resolve() => ++lookups == 1 ? lookup.Task : Task.FromResult(0);
                async Task Apply(int _, float delta) { applied.Add(delta); if (applied.Count == 1) await gate.Task; }

                var first = steps.AddAsync(0.05f, Resolve, Apply);
                _ = steps.AddAsync(0.05f, Resolve, Apply); // while looking up the player
                lookup.SetResult(0);
                await Task.Yield();
                _ = steps.AddAsync(0.05f, Resolve, Apply); // while applying
                _ = steps.AddAsync(0.05f, Resolve, Apply);
                Check(applied.Count == 1, "operations overlapped");
                gate.SetResult();
                await first;
                Check(applied.Count == 2 && Near(applied.Sum(), 0.2), $"applied {string.Join(",", applied)}");
            }),
            ("a failed step is not replayed", async () => {
                var steps = new StepCoalescer();
                try { await steps.AddAsync<int>(0.5f, () => throw new IOException(), (_, _) => Task.CompletedTask); }
                catch (IOException) { }
                float applied = 0;
                await steps.AddAsync(0.05f, () => Task.FromResult(0), (_, d) => { applied += d; return Task.CompletedTask; });
                Check(Near(applied, 0.05), "stale delta replayed");
            }),

            // ---------------------------------------------------------------- settings file
            ("a healthy file loads unchanged and is not backed up", () => Sync(() => {
                var (dir, path) = NewFile("""{"Position":"BottomLeft","Scale":1.2,"PlayerVolumes":{"spotify":0.4},"LyricFontFamily":"Old"}""");
                var s = new SettingsStore(path, true).Load();
                Check(s.Position == IslandPosition.BottomLeft && s.Scale == 1.2 && Near(s.PlayerVolumes["SPOTIFY"], 0.4), "values");
                Check(s.LyricChineseFontFamily == "Old" && s.Hotkeys.Count == AppSettings.DefaultHotkeys().Count, "migration");
                Check(Directory.GetFiles(dir).Length == 1, "extra files");
            })),
            ("a legacy global volume is ignored", () => Sync(() => {
                var (_, path) = NewFile("""{"PlayerVolume":0.3,"VolumeStep":0.1}""");
                var store = new SettingsStore(path, true);
                var s = store.Load();
                Check(s.PlayerVolumes.IsEmpty && s.VolumeStep == 0.1, "legacy volume migrated or file rejected");
            })),
            ("volumes round trip and copy", () => Sync(() => {
                var (_, path) = NewFile(null);
                var store = new SettingsStore(path, true);
                var s = store.Load();
                s.PlayerVolumes["kugou"] = 0.25;
                store.Save(s);
                var reloaded = new SettingsStore(path, true).Load();
                Check(Near(reloaded.PlayerVolumes["kugou"], 0.25), "not persisted");
                var copy = new AppSettings();
                copy.CopyFrom(reloaded);
                reloaded.PlayerVolumes["kugou"] = 0.9;
                Check(Near(copy.PlayerVolumes["KuGou"], 0.25), "CopyFrom dropped or shared the dictionary");
            })),
            ("invalid volumes and null references are cleaned", () => Sync(() => {
                var (_, path) = NewFile("""
                    {"PlayerVolumes":{"ok":1,"zero":0,"negative":-1,"big":2,"C:\\x\\y.exe":0.5},
                     "SolidColor":null,"LyricFontFamily":null,"Hotkeys":null,"SongLyricCalibrations":{"a":null}}
                    """);
                var s = new SettingsStore(path, true).Load();
                Check(s.PlayerVolumes.Keys.SequenceEqual(["ok"]), "filter: " + string.Join(",", s.PlayerVolumes.Keys));
                Check(s.SolidColor == "#FF000000" && s.LyricFontFamily == "" && s.Hotkeys.Count > 0 && s.SongLyricCalibrations.Count == 0, "null defaults");
            })),
            ("bad items are dropped one by one and the original is kept", () => Sync(() => {
                const string json = """
                    {"Position":"SomewhereNew","Material":"Solid","CornerRadius":"round","Scale":1.3,
                     "SongLyricCalibrations":{"good":{"OffsetMs":400},"bad":{"OffsetMs":"soon"},"alsoBad":7},
                     "Hotkeys":{"PlayPause":{"Modifiers":1,"Key":65},"FutureAction":{"Modifiers":1,"Key":66},"Next":null},
                     "PlayerVolumes":{"spotify":0.4,"netease":"loud"},
                     "Unknown":{"x":1}}
                    """;
                var (dir, path) = NewFile(json);
                var store = new SettingsStore(path, true);
                var s = store.Load();
                Check(s.Position == IslandPosition.TopCenter && s.CornerRadius == 30, "bad values should be default");
                Check(s.Material == IslandMaterial.Solid && s.Scale == 1.3, "good values lost");
                Check(s.SongLyricCalibrations.Count == 1 && s.SongLyricCalibrations["good"].OffsetMs == 400, "calibrations");
                Check(s.Hotkeys[HotkeyAction.PlayPause]!.Key == 65 && s.Hotkeys[HotkeyAction.Next] is null, "hotkeys");
                Check(s.PlayerVolumes.Count == 1 && Near(s.PlayerVolumes["spotify"], 0.4), "volumes");
                var backup = Backups(dir).Single();
                Check(File.ReadAllText(backup) == json && File.ReadAllText(path) == json, "backup or original");
                store.Save(s);
                Check(File.ReadAllText(backup) == json && new SettingsStore(path, true).Load().Scale == 1.3, "save after recovery");
                Check(Backups(dir).Length == 1, "second backup");
            })),
            ("unparsable files fall back to defaults after a backup", () => Sync(() => {
                foreach (var content in new[] { "{\"Scale\":1.3,", "", "null", "[1]", "\0\0\0\0" })
                {
                    var (dir, path) = NewFile(content);
                    var s = new SettingsStore(path, true).Load();
                    Check(s.Scale == 1.0 && File.ReadAllText(Backups(dir).Single()) == content, $"content '{content}'");
                }
            })),
            ("only a few own backups are kept", () => Sync(() => {
                var (dir, path) = NewFile(null);
                string foreign = Path.Combine(dir, "settings.corrupt-mine.json");
                File.WriteAllText(foreign, "keep");
                for (int i = 1; i <= 6; i++)
                {
                    File.WriteAllText(path, "broken " + i);
                    new SettingsStore(path, true).Load();
                    new SettingsStore(path, true).Load(); // same content again
                }
                var own = Backups(dir).Where(f => f != foreign).Select(File.ReadAllText).Order().ToArray();
                Check(own.SequenceEqual(["broken 4", "broken 5", "broken 6"]), "kept: " + string.Join(",", own));
                Check(File.Exists(foreign), "deleted a file it did not create");
            })),
            ("a locked file is retried", async () => {
                var (dir, path) = NewFile("""{"Scale":1.4}""");
                var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                var release = Task.Delay(150).ContinueWith(_ => locked.Dispose());
                var s = new SettingsStore(path, true).Load();
                await release;
                Check(s.Scale == 1.4 && Directory.GetFiles(dir).Length == 1, "gave up too early or treated as corrupt");
            }),
            ("a file that stays unreadable is never overwritten", () => Sync(() => {
                const string json = """{"Scale":1.4}""";
                var (dir, path) = NewFile(json);
                var store = new SettingsStore(path, true);
                AppSettings s;
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    s = store.Load();
                    store.AllowReplace(); // still locked: stays protected
                }
                Check(store.IsProtected && s.Scale == 1.0, "not protected");
                store.Save(s);
                Check(File.ReadAllText(path) == json && Directory.GetFiles(dir).Length == 1, "overwritten or marked corrupt");
                store.AllowReplace(); // explicit import / reset
                store.Save(s);
                Check(File.ReadAllText(Backups(dir).Single()) == json && File.ReadAllText(path) != json, "explicit replace");
            })),
            ("persist:false writes nothing", () => Sync(() => {
                var (dir, path) = NewFile("""{"Scale":"x","CornerRadius":12}""");
                var store = new SettingsStore(path, false);
                var s = store.Load();
                store.AllowReplace();
                store.Save(s);
                Check(s.CornerRadius == 12, "not recovered");
                Check(Directory.GetFiles(dir).Single() == path && File.ReadAllText(path).Contains("\"x\""), "wrote to disk");
            })),
            ("a missing file gives defaults without writing", () => Sync(() => {
                var path = Path.Combine(Root, "absent", "settings.json");
                var store = new SettingsStore(path, true);
                Check(store.Load().Hotkeys.Count > 0 && !store.IsProtected && !Directory.Exists(Path.GetDirectoryName(path)), "missing file");
            })),
            ("serialized settings contain the new field only", () => Sync(() => {
                var s = new AppSettings();
                s.PlayerVolumes["spotify"] = 0.4;
                using var json = JsonDocument.Parse(JsonSerializer.Serialize(s, SettingsStore.Json));
                Check(!json.RootElement.TryGetProperty("PlayerVolume", out _) &&
                    Near(json.RootElement.GetProperty("PlayerVolumes").GetProperty("spotify").GetDouble(), 0.4), "shape");
            })),

            // ---------------------------------------------------------------- change areas
            ("every setting belongs to an area and is copied", () => Sync(() => {
                var names = typeof(AppSettings).GetProperties().Select(p => p.Name).ToArray();
                Check(names.Order().SequenceEqual(SettingsTracker.Fields.Select(f => f.Name).Order()),
                    "unlisted: " + string.Join(",", names.Except(SettingsTracker.Fields.Select(f => f.Name))));
                foreach (var property in typeof(AppSettings).GetProperties())
                {
                    var changed = Changed(property);
                    var tracker = new SettingsTracker(new AppSettings());
                    var expected = SettingsTracker.Fields.Single(f => f.Name == property.Name).Area;
                    Check(tracker.TakeChanges(changed) == expected, $"{property.Name} not reported");
                    Check(tracker.TakeChanges(changed) == SettingsArea.None, $"{property.Name} reported twice");
                    var copy = new AppSettings();
                    copy.CopyFrom(changed);
                    Check(JsonSerializer.Serialize(copy) == JsonSerializer.Serialize(changed), $"CopyFrom drops {property.Name}");
                }
            })),
            ("in-place edits of dictionaries are noticed", () => Sync(() => {
                var s = new AppSettings();
                var tracker = new SettingsTracker(s);
                s.Hotkeys[HotkeyAction.Next] = null;
                Check(tracker.TakeChanges(s) == SettingsArea.Hotkeys, "hotkey removed");
                s.SongLyricCalibrations["a"] = new LyricCalibration(200, 1);
                Check(tracker.TakeChanges(s) == SettingsArea.Lyrics, "calibration added");
                s.SongLyricCalibrations["a"] = new LyricCalibration(200, 1);
                Check(tracker.TakeChanges(s) == SettingsArea.None, "equal calibration");
                s.OffsetX = 5; // applied while dragging, reported by the next update
                s.Scale = 1.2;
                Check(tracker.TakeChanges(s) == (SettingsArea.Placement | SettingsArea.Size), "combined");
            })),
            ("an unknown motion value falls back to Windows", () => Sync(() => {
                var (_, path) = NewFile("""{"Motion":7,"NotifiedUpdateVersion":null}""");
                var s = new SettingsStore(path, true).Load();
                Check(s.Motion == MotionPreference.System && s.NotifiedUpdateVersion == "", "not normalized");
            })),

            // ---------------------------------------------------------------- timer
            ("a countdown survives pausing, extending and sleep", () => Sync(() => {
                var (timer, clock) = NewTimer();
                timer.StartCountdown(TimeSpan.FromMinutes(10));
                clock.Advance(4);
                Check(timer.Remaining == TimeSpan.FromMinutes(6) && Near(timer.Fraction, 0.6), "running");
                timer.Pause();
                clock.Advance(60);
                Check(timer.Remaining == TimeSpan.FromMinutes(6) && timer.CheckElapsed(new()) is null, "paused");
                timer.Add(TimeSpan.FromMinutes(5));
                timer.Resume();
                timer.Add(TimeSpan.FromMinutes(1));
                Check(timer.Remaining == TimeSpan.FromMinutes(12), "extended");
                clock.Advance(500); // asleep
                var done = timer.CheckElapsed(new());
                Check(done is { Finished: TimerPhase.Countdown, Next: TimerPhase.Idle } && done.EndedAt < clock.Now && !timer.IsActive, "finished");
                Check(timer.CheckElapsed(new()) is null, "reported twice");
            })),
            ("a pomodoro cycle ends with a long break", () => Sync(() => {
                var (timer, clock) = NewTimer();
                var plan = new PomodoroPlan(Rounds: 2);
                timer.StartPomodoro(plan);
                var seen = new List<TimerPhase>();
                for (int i = 0; i < 4; i++)
                {
                    clock.Advance(timer.State.Total.TotalMinutes);
                    var done = timer.CheckElapsed(plan)!;
                    seen.Add(done.Next);
                    Check(!done.NextIsRunning && timer.IsWaiting, "did not wait");
                    timer.Resume();
                }
                Check(seen.SequenceEqual([TimerPhase.ShortBreak, TimerPhase.Focus, TimerPhase.LongBreak, TimerPhase.Focus]), string.Join(",", seen));
                Check(timer.State.CompletedFocus == 0, "cycle not reset");
            })),
            ("auto-continue starts one full phase after a long sleep", () => Sync(() => {
                var (timer, clock) = NewTimer();
                var plan = new PomodoroPlan(AutoContinue: true);
                timer.StartPomodoro(plan);
                clock.Advance(600);
                Check(timer.CheckElapsed(plan) is { Next: TimerPhase.ShortBreak, NextIsRunning: true }, "next");
                Check(timer.Remaining == TimeSpan.FromMinutes(5) && timer.CheckElapsed(plan) is null, "missed phases piled up");
                timer.Skip(plan);
                Check(timer.State is { Phase: TimerPhase.Focus, CompletedFocus: 1 }, "skip break");
                timer.Skip(plan);
                Check(timer.State is { Phase: TimerPhase.ShortBreak, CompletedFocus: 1 }, "a skipped focus counted");
            })),
            ("a saved timer is restored, nonsense is not", () => Sync(() => {
                var (timer, clock) = NewTimer();
                timer.StartCountdown(TimeSpan.FromMinutes(10));
                var saved = JsonSerializer.Deserialize<TimerState>(JsonSerializer.Serialize(timer.State));
                clock.Advance(3);
                var restored = new TimerEngine(() => clock.Now);
                restored.Restore(saved);
                Check(restored.IsRunning && restored.Remaining == TimeSpan.FromMinutes(7), "restore");
                foreach (var bad in new[] { null, saved! with { Total = TimeSpan.Zero }, saved with { Phase = (TimerPhase)9 },
                    saved with { EndsAt = clock.Now.AddDays(2) }, saved with { EndsAt = null, Remaining = TimeSpan.FromHours(5) } })
                {
                    var fresh = new TimerEngine(() => clock.Now);
                    fresh.Restore(bad);
                    Check(!fresh.IsActive, "accepted " + bad);
                }
            })),
            ("timer text", () => Sync(() => {
                Check(TimerEngine.Format(TimeSpan.FromMinutes(25)) == "25:00" && TimerEngine.Format(TimeSpan.FromSeconds(59.2)) == "01:00", "round up");
                Check(TimerEngine.Format(TimeSpan.FromSeconds(3725)) == "1:02:05" && TimerEngine.Format(TimeSpan.FromSeconds(-3)) == "00:00", "hours, negative");
            })),
        };
        tests = [.. tests, .. QuotaTests.All];

        int failed = 0;
        foreach (var (name, run) in tests)
        {
            try { await run(); Console.WriteLine($"PASS {name}"); }
            catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
        }
        Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed");
        try { Directory.Delete(Root, recursive: true); } catch { }
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Default settings with one property set to something else.</summary>
    private static AppSettings Changed(System.Reflection.PropertyInfo property)
    {
        var settings = new AppSettings();
        object? value = property.GetValue(settings);
        value = property.Name switch
        {
            nameof(AppSettings.PlayerVolumes) => new System.Collections.Concurrent.ConcurrentDictionary<string, double> { ["x"] = 0.5 },
            nameof(AppSettings.SongLyricCalibrations) => new Dictionary<string, LyricCalibration> { ["x"] = new(200, 1) },
            nameof(AppSettings.Hotkeys) => new Dictionary<HotkeyAction, HotkeyBinding?>(),
            _ => value switch
            {
                bool b => !b,
                int i => i + 1,
                double d => d / 2 + 0.1,
                Enum e => Enum.GetValues(e.GetType()).Cast<object>().First(o => !o.Equals(e)),
                _ => "changed",
            },
        };
        property.SetValue(settings, value);
        return settings;
    }

    private sealed class Clock
    {
        public DateTimeOffset Now { get; private set; } = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        public void Advance(double minutes) => Now += TimeSpan.FromMinutes(minutes);
    }

    private static (TimerEngine Timer, Clock Clock) NewTimer()
    {
        var clock = new Clock();
        return (new TimerEngine(() => clock.Now), clock);
    }

    private static (string Directory, string Path) NewFile(string? content)
    {
        var directory = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "settings.json");
        if (content is not null)
            File.WriteAllText(path, content);
        return (directory, path);
    }

    private static string[] Backups(string directory) => Directory.GetFiles(directory, "settings.corrupt-*.json");

    private sealed class FakeSession(string id, float level) : IPlayerSession
    {
        private float _level = level;
        public string Id => id;
        public bool IsActive { get; set; } = true;
        public bool IsExpired { get; set; }
        public int Writes { get; private set; }
        public float Level { get => _level; set { _level = value; Writes++; } }
        /// <summary>The volume mixer or the player itself changing the level.</summary>
        public void SetExternally(float value) => _level = value;
    }

    private sealed class Fixture
    {
        public PlayerVolumeController Controller { get; } = new();
        public Dictionary<string, double> Memory { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool TakeChanged() => Controller.TakeMemoryChanged();
        public VolumeState? Get(params IPlayerSession[] sessions) => Controller.Get(Spotify, sessions, Memory);
        public VolumeState? Mute(params IPlayerSession[] sessions) => Controller.ToggleMute(Spotify, sessions, Memory);
        public VolumeState? Set(IPlayerSession[] sessions, float level) => Controller.Set(Spotify, sessions, Memory, level);
        public VolumeState? Step(IPlayerSession[] sessions, float delta) => Controller.Step(Spotify, sessions, Memory, delta);
    }
}
