using System.Net;
using System.Text.Json;
using LaLaLand.Services.Quota;

/// <summary>Quota parsing, transport rules, alerts, encryption and the CC Switch import; no real service is contacted.</summary>
internal static class QuotaTests
{
    private static void Check(bool passed, string reason) { if (!passed) throw new InvalidOperationException(reason); }
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
    private static Task Sync(Action action) { action(); return Task.CompletedTask; }

    public static readonly (string Name, Func<Task> Run)[] All =
    [
        ("sub2api: quota, windows, subscription and wallet", () => Sync(() => {
            var key = QuotaProviders.Sub2Api(Json("""
                {"mode":"quota_limited","isValid":true,"status":"active","quota":{"limit":100,"used":25,"remaining":75,"unit":"USD"},"remaining":75,"unit":"USD",
                 "rate_limits":[{"window":"5h","limit":10,"used":9,"remaining":1,"reset_at":"2026-12-23T12:00:00Z"},{"window":"7d","limit":0,"used":1}]}
                """));
            Check(key.Meters.Count == 2 && key.Meters[0].Used == 0.25 && key.Balance is null, "quota");
            Check(key.Tightest is { Label: "5 小时" } t && t.ResetsAt!.Value.Hour == 12 && Math.Abs(t.Left - 0.1) < 1e-9, "tightest window");
            var plan = QuotaProviders.Sub2Api(Json("""
                {"mode":"unrestricted","isValid":true,"planName":"Claude Max","unit":"USD","remaining":-1,
                 "subscription":{"daily_usage_usd":3,"weekly_usage_usd":10,"monthly_usage_usd":20,"daily_limit_usd":12,"weekly_limit_usd":null,"monthly_limit_usd":0}}
                """));
            Check(plan is { Plan: "Claude Max", Balance: null, Meters: [{ Label: "每日", Used: 0.25 }] }, "subscription");
            var wallet = QuotaProviders.Sub2Api(Json("""{"mode":"unrestricted","isValid":true,"planName":"钱包余额","remaining":12.5,"unit":"USD","balance":12.5}"""));
            Check(wallet is { Balance: 12.5m, Meters.Count: 0, Plan: "" }, "wallet");
            Check(Message(() => QuotaProviders.Sub2Api(Json("""{"isValid":false}"""))) == "密钥已失效", "invalid key");
            Check(Message(() => QuotaProviders.Sub2Api(Json("""{"hello":1}"""))) != "", "foreign answer accepted");
        })),
        ("other services", () => Sync(() => {
            var deepSeek = QuotaProviders.DeepSeek(Json("""{"is_available":true,"balance_infos":[{"currency":"USD","total_balance":"0.00"},{"currency":"CNY","total_balance":"110.05"}]}"""));
            Check(deepSeek is { Balance: 110.05m, Unit: "CNY", Note: "" }, "DeepSeek");
            var both = QuotaProviders.DeepSeek(Json("""{"balance_infos":[{"currency":"CNY","total_balance":"1"},{"currency":"USD","total_balance":"2"}]}"""));
            Check(both.Balance == 1 && both.Note == "另有 $2.00", "currencies were mixed");
            var newApi = QuotaProviders.NewApi(Json("""{"hard_limit_usd":20}"""), Json("""{"total_usage":500}"""));
            Check(newApi is { Balance: 15, Meters: [{ Used: 0.25 }] }, "New API");
            Check(QuotaProviders.NewApi(Json("""{"hard_limit_usd":100000000}"""), Json("""{"total_usage":500}""")).Note.Contains("不限额"), "unlimited");
            Check(QuotaProviders.Moonshot(Json("""{"data":{"available_balance":49.5}}"""), "https://api.moonshot.cn/") is { Unit: "CNY", Balance: 49.5m }, "Moonshot");
            var router = QuotaProviders.OpenRouter(Json("""{"data":{"total_credits":5,"total_usage":3.1}}"""), Json("""{"data":{"limit":30,"limit_remaining":30}}"""));
            Check(router.Balance == 1.9m && router.Meters.Single().Left == 1, "OpenRouter");
            Check(QuotaProviders.OpenRouter(Json("""{"data":{"total_credits":5,"total_usage":3}}"""), null).Meters.Count == 0, "OpenRouter without key info");
            var glm = QuotaProviders.ZAi(Json("""
                {"success":true,"data":{"level":"pro","limits":[{"type":"TOKENS_LIMIT","unit":3,"number":5,"percentage":40,"nextResetTime":1790000000000},
                 {"type":"TIME_LIMIT","unit":5,"number":1,"usage":1000,"currentValue":100,"remaining":900,"percentage":10},{"type":"NEW_LIMIT"}]}}
                """));
            Check(glm.Meters.Count == 2 && glm.Meters[0] is { Label: "5 小时", Used: 0.4, ResetsAt: not null } && glm.Plan == "pro", "GLM");
            var kimi = QuotaProviders.KimiCode(Json("""
                {"usage":{"limit":"100","remaining":"74","resetTime":"2026-12-29T00:00:00Z"},
                 "limits":[{"window":{"duration":300,"timeUnit":"TIME_UNIT_MINUTE"},"detail":{"limit":"100","used":"15"}}]}
                """));
            Check(kimi.Meters.Select(m => m.Label).SequenceEqual(["5 小时", "每周"]) && Math.Abs(kimi.Meters[1].Used - 0.26) < 1e-9, "Kimi");
            Check(QuotaProviders.LiteLlm(Json("""{"info":{"spend":2,"max_budget":null}}""")).Note.Contains("$2.00"), "LiteLLM without budget");
            var codex = QuotaProviders.Codex(Json("""
                {"rateLimits":{"primary":{"usedPercent":32,"windowDurationMins":300,"resetsAt":1790000000},"secondary":{"usedPercent":5,"windowDurationMins":10080,"resetsAt":null},
                 "credits":{"hasCredits":false,"unlimited":false,"balance":"0"},"planType":"plus"}}
                """));
            Check(codex is { Plan: "plus", Balance: null, Meters: [{ Label: "5 小时" }, { Label: "每周" }] }, "Codex");
        })),
        ("Google AI plan groups", () => Sync(() => {
            var r = QuotaProviders.Antigravity(Json("""
                {"status":"SUCCESS","command":{"name":"usage","data":{"groups":[
                 {"name":"Claude and GPT models","buckets":[{"window":"weekly","remaining_fraction":1},{"window":"5h"}]},
                 {"name":"Gemini Models","buckets":[{"window":"weekly","remaining_fraction":0.439,"reset_time":"2026-12-28T02:39:03Z"},{"window":"5h","remaining_fraction":0.6873,"reset_time":"0001-01-01T00:00:00Z"}]}]}}}
                """));
            Check(r.Meters.Select(m => m.FullLabel).SequenceEqual(["Gemini 5 小时", "Gemini 每周", "Claude / GPT 每周"]), string.Join(",", r.Meters.Select(m => m.FullLabel)));
            Check(r.Meters[0].ResetsAt is null && r.Meters[1].ResetsAt is not null && QuotaText.Percent(r.Tightest!.Left) == "43%", "values");
            Check(Message(() => QuotaProviders.Antigravity(Json("""{"status":"ERROR","response":"sign in"}"""))).Contains("agy login"), "signed out");
        })),
        ("Claude Code settings are changed by one entry and restored exactly", () => Sync(() => {
            foreach (var original in new[] { "{\r\n  \"env\": { \"A\": \"中文\" },\r\n  // note\r\n  \"tui\": 1\r\n}", "{\"a\":1}", "{}", "{\n}\n" })
            {
                var (claude, settings, _) = NewClaude(original);
                claude.Install();
                Check(claude.IsInstalled && File.ReadAllText(settings) != original, "not installed: " + original);
                claude.Install(); // again: no second entry
                Check(File.ReadAllText(settings).Split("statusLine\"").Length == 2, "duplicate entry");
                Check(File.ReadAllText(settings + ".lalaland-backup") == original, "backup");
                Check(claude.Uninstall() && !claude.IsInstalled, "uninstall");
                Check(File.ReadAllText(settings).ReplaceLineEndings("").Replace(" ", "") == original.ReplaceLineEndings("").Replace(" ", ""), "not restored: " + File.ReadAllText(settings));
            }
            foreach (var untouched in new[] { """{"statusLine":{"type":"command","command":"mine.sh"}}""", "{broken", "[1]" })
            {
                var (claude, settings, _) = NewClaude(untouched);
                Check(Message(claude.Install).Contains("未作修改") && File.ReadAllText(settings) == untouched && !claude.IsInstalled, "changed: " + untouched);
            }
            var (fresh, path, _) = NewClaude(null);
            fresh.Install();
            Check(fresh.IsInstalled && File.Exists(path), "no settings file yet");
        })),
        ("the status line script stores only the limits", () => Sync(() => {
            var (claude, settings, data) = NewClaude("{}");
            var now = DateTimeOffset.UtcNow;
            claude.Install();
            Check(Message(() => claude.Read(now)).Contains("等待数据"), "no data yet");
            string output = RunStatusLine(settings, """{"cwd":"C:\\用户\\项目","session_id":"secret","rate_limits":{"five_hour":{"used_percentage":31.5,"resets_at":AAA},"seven_day":{"used_percentage":60,"resets_at":BBB}}}"""
                .Replace("AAA", now.AddHours(2).ToUnixTimeSeconds().ToString()).Replace("BBB", now.AddDays(-1).ToUnixTimeSeconds().ToString()));
            Check(output == "5h 68% left | 7d 40% left", "output: " + output);
            string stored = File.ReadAllText(Path.Combine(data, "claude-usage.json"));
            Check(!stored.Contains("secret") && !stored.Contains("cwd"), "stored too much");
            var reading = claude.Read(now);
            Check(reading is { Note: "", Meters: [{ Label: "5 小时" }] } && Math.Abs(reading.Meters[0].Used - 0.315) < 1e-9, "an expired window was kept");
            Check(RunStatusLine(settings, """{"model":{}}""") == "" && RunStatusLine(settings, "oops") == "" && File.ReadAllText(Path.Combine(data, "claude-usage.json")) == stored, "overwritten without data");
            Check(claude.Read(now.AddHours(1)).Note.Contains("数据截至") && claude.Read(now.AddDays(9)).Note.Contains("已重置"), "age");
        })),
        ("custom fields", () => Sync(() => {
            var account = new QuotaAccount { Kind = QuotaKind.Custom, RemainingField = "data.0.left", LimitField = "data.0.total", Unit = "CNY" };
            Check(QuotaProviders.Custom(Json("""{"data":[{"left":"30","total":120}]}"""), account) is { Balance: 30, Unit: "CNY", Meters: [{ Used: 0.75 }] }, "values");
            Check(Message(() => QuotaProviders.Custom(Json("""{"data":[]}"""), account)).Contains("data.0.left"), "missing field not named");
        })),
        ("a relay is recognized by trying its interfaces", async () => {
            var stub = new Stub(r => r.RequestUri!.AbsolutePath switch
            {
                "/user/balance" => Ok("""{"is_active":true,"balance":7.5}"""),
                "/v1/usage" => new(HttpStatusCode.OK) { Content = new StringContent("<html>") },
                _ => new(HttpStatusCode.NotFound),
            });
            var reading = await new QuotaClient(stub).FetchAsync(new() { BaseUrl = "https://relay.example/v1/" }, "k-1", default);
            Check(reading.Balance == 7.5m, "balance");
            Check(stub.Requests.All(r => r.Uri.Host == "relay.example" && r.Auth == "Bearer k-1"), "wrong host or key");
        }),
        ("errors are explained without leaking anything", async () => {
            const string secret = "sk-very-secret";
            foreach (var (response, expected) in new (Func<HttpResponseMessage>, string)[]
            {
                (() => new(HttpStatusCode.Unauthorized) { Content = new StringContent(secret) }, "密钥无效"),
                (() => new(HttpStatusCode.BadGateway), "502"),
                (() => new(HttpStatusCode.Redirect) { Headers = { Location = new("https://evil.example/") } }, "302"),
                (() => throw new HttpRequestException(secret), "无法连接"),
            })
            {
                var stub = new Stub(_ => response());
                try { await new QuotaClient(stub).FetchAsync(new() { Kind = QuotaKind.DeepSeek, BaseUrl = "https://a.example" }, secret, default); Check(false, "no error"); }
                catch (QuotaException ex) { Check(ex.Message.Contains(expected) && !ex.Message.Contains(secret), ex.Message); }
                Check(stub.Requests.Count == 1 && stub.Requests[0].Uri.Host == "a.example", "followed or retried");
            }
            foreach (var bad in new[] { "", "ftp://a", "https://user:pw@a.example", "a.example" })
                Check(Message(() => QuotaClient.Root(bad)).Contains("地址无效"), "accepted " + bad);
            Check(QuotaClient.Root("https://a.example/x/v1/") == "https://a.example/x" && QuotaClient.Root("http://1.2.3.4:8080/v1") == "http://1.2.3.4:8080", "root");
        }),
        ("alerts fire once per level and after a reset", () => Sync(() => {
            var account = new QuotaAccount { Name = "站点" };
            var levels = new Dictionary<string, int>();
            string At(double left) => string.Join("|", QuotaAlerts.Evaluate(levels, account, new([new("每周", 1 - left)]), 0.2));
            Check(At(0.5) == "" && At(0.2).Contains("剩余 20%") && At(0.15) == "", "low");
            Check(At(0.22) == "" && At(0.18) == "", "hovering");
            Check(At(0.04).Contains("剩余 4%") && At(0).Length == 0, "critical");
            Check(At(1).Contains("已恢复") && levels.Count == 0 && At(1) == "", "refilled");
        })),
        ("keys are encrypted for this user", () => Sync(() => {
            string sealedKey = SecretProtector.Protect("sk-测试-123");
            Check(!sealedKey.Contains("123") && SecretProtector.Unprotect(sealedKey) == "sk-测试-123", "round trip");
            Check(SecretProtector.Unprotect("bm90IGVuY3J5cHRlZA==") is null && SecretProtector.Unprotect("%%") is null && SecretProtector.Unprotect("") == "", "damaged value");
        })),
        ("CC Switch entries", () => Sync(() => {
            var claude = CcSwitchImport.Extract("A", """{"env":{"ANTHROPIC_BASE_URL":"https://relay.example/","ANTHROPIC_AUTH_TOKEN":"k1"}}""");
            Check(claude is { Kind: QuotaKind.Relay, BaseUrl: "https://relay.example", Key: "k1" }, "claude");
            var codex = CcSwitchImport.Extract("B", """{"auth":{"OPENAI_API_KEY":"k2"},"config":"model = \"x\"\n[model_providers.a]\nbase_url = \"https://relay.example/v1\"\n"}""");
            Check(codex is { BaseUrl: "https://relay.example", Key: "k2" }, "codex");
            Check(CcSwitchImport.Extract("C", """{"env":{"ANTHROPIC_BASE_URL":"https://api.deepseek.com/anthropic","ANTHROPIC_AUTH_TOKEN":"k"}}""") is { Kind: QuotaKind.DeepSeek, BaseUrl: "https://api.deepseek.com" }, "deepseek");
            Check(CcSwitchImport.Extract("D", """{"env":{}}""") is null && CcSwitchImport.Extract("E", "oops") is null, "incomplete");
            Check(CcSwitchImport.Guess("notdeepseek.com") == QuotaKind.Relay, "similar host");
        })),
        ("texts", () => Sync(() => {
            var now = DateTimeOffset.UnixEpoch;
            Check(QuotaText.Money(1234.567m, "usd") == "$1,234.56" && QuotaText.Money(3, "点数") == "3.00 点数", "money");
            Check(QuotaText.Until(now.AddMinutes(130), now) == "2 小时 10 分后重置" && QuotaText.Until(now.AddHours(50), now) == "2 天 2 小时后重置", "until");
            Check(QuotaText.Percent(0.999) == "99%" && QuotaText.Percent(0.29) == "29%", "percent");
        })),
    ];

    private static string Message(Action action)
    {
        try { action(); return ""; }
        catch (QuotaException ex) { return ex.Message; }
    }

    private static (ClaudeStatusLine Claude, string Settings, string Data) NewClaude(string? settings)
    {
        // Spaces and Chinese characters, like a real user folder.
        string root = Path.Combine(Path.GetTempPath(), "LaLaLand-Settings-Tests", Guid.NewGuid().ToString("N"), "用户 名");
        string claude = Path.Combine(root, ".claude"), data = Path.Combine(root, "data");
        Directory.CreateDirectory(claude);
        string path = Path.Combine(claude, "settings.json");
        if (settings is not null) File.WriteAllText(path, settings);
        return (new ClaudeStatusLine(claude, data), path, data);
    }

    /// <summary>Runs the configured command the way Claude Code does.</summary>
    private static string RunStatusLine(string settings, string input)
    {
        string command = Json(File.ReadAllText(settings)).GetProperty("statusLine").GetProperty("command").GetString()!;
        int space = command.IndexOf(' ');
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(command[..space], command[space..])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new System.Text.UTF8Encoding(false),
        })!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(Uri Uri, string? Auth)> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString()));
            return Task.FromResult(answer(request));
        }
    }
}
