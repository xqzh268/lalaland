using System.Globalization;
using System.Text.Json;

namespace LaLaLand.Services.Quota;

/// <summary>What the settings need to know about a kind of service.</summary>
public sealed record QuotaKindInfo(QuotaKind Kind, string Name, string DefaultUrl, bool NeedsKey, string Hint)
{
    /// <summary>Plan with 5-hour and weekly windows, read through a tool on this computer; no address or key.</summary>
    public bool IsSubscription => Kind is QuotaKind.Codex or QuotaKind.Claude or QuotaKind.Antigravity;
}

/// <summary>Where each service reports usage and how its answer is read. No network code here.</summary>
public static class QuotaProviders
{
    /// <param name="Paths">Requested one after the other; the parser gets all answers.</param>
    /// <param name="Optional">Number of trailing paths that may fail.</param>
    internal sealed record Query(string[] Paths, Func<JsonElement?[], QuotaReading> Parse, int Optional = 0);

    public static readonly IReadOnlyList<QuotaKindInfo> Kinds =
    [
        new(QuotaKind.Codex, "OpenAI 订阅（Codex）", "", false, "通过本机的 Codex 命令行查询，不读取登录凭据"),
        new(QuotaKind.Claude, "Claude 订阅（Claude Code）", "", false, "通过 Claude Code 官方的状态栏功能获取，不读取登录凭据。保存时会先征求同意，再在 Claude Code 配置中加入一项状态栏；使用 Claude Code 时更新"),
        new(QuotaKind.Antigravity, "Google AI 订阅（Antigravity）", "", false, "通过本机的 Antigravity 命令行（agy）查询，不读取登录凭据，不消耗额度"),
        new(QuotaKind.Relay, "中转站（自动识别）", "", true, "支持 sub2api、New API / One API 及 /user/balance 接口"),
        new(QuotaKind.DeepSeek, "DeepSeek", "https://api.deepseek.com", true, "账户余额"),
        new(QuotaKind.Moonshot, "Moonshot / Kimi 开放平台", "https://api.moonshot.cn", true, "账户余额；国际站改为 https://api.moonshot.ai"),
        new(QuotaKind.OpenRouter, "OpenRouter", "https://openrouter.ai", true, "账户余额与密钥限额"),
        new(QuotaKind.ZAi, "智谱 GLM Coding Plan", "https://open.bigmodel.cn", true, "套餐额度；国际站改为 https://api.z.ai"),
        new(QuotaKind.KimiCode, "Kimi Code", "https://api.kimi.com", true, "套餐额度"),
        new(QuotaKind.SiliconFlow, "SiliconFlow 国际站", "https://api.siliconflow.com", true, "账户余额；国内站已停用该接口"),
        new(QuotaKind.LiteLlm, "LiteLLM", "", true, "密钥预算"),
        new(QuotaKind.Custom, "自定义接口", "", true, "填写返回 JSON 的地址与字段名"),
    ];

    public static QuotaKindInfo Info(QuotaKind kind) => Kinds.First(k => k.Kind == kind);

    /// <summary>Alternatives in the order to try.</summary>
    internal static IReadOnlyList<Query> Queries(QuotaAccount account, DateTimeOffset now) => account.Kind switch
    {
        QuotaKind.Relay =>
        [
            new(["/v1/usage"], a => Sub2Api(a[0]!.Value)),
            new(["/v1/dashboard/billing/subscription", $"/v1/dashboard/billing/usage?start_date={now.AddDays(-99):yyyy-MM-dd}&end_date={now.AddDays(1):yyyy-MM-dd}"],
                a => NewApi(a[0]!.Value, a[1]!.Value)),
            new(["/user/balance"], a => PlainBalance(a[0]!.Value)),
        ],
        QuotaKind.DeepSeek => [new(["/user/balance"], a => DeepSeek(a[0]!.Value))],
        QuotaKind.Moonshot => [new(["/v1/users/me/balance"], a => Moonshot(a[0]!.Value, account.BaseUrl))],
        QuotaKind.OpenRouter => [new(["/api/v1/credits", "/api/v1/key"], a => OpenRouter(a[0]!.Value, a[1]), Optional: 1)],
        QuotaKind.SiliconFlow => [new(["/v1/user/info"], a => SiliconFlow(a[0]!.Value))],
        QuotaKind.ZAi => [new(["/api/monitor/usage/quota/limit"], a => ZAi(a[0]!.Value))],
        QuotaKind.KimiCode => [new(["/coding/v1/usages"], a => KimiCode(a[0]!.Value))],
        QuotaKind.LiteLlm => [new(["/key/info"], a => LiteLlm(a[0]!.Value))],
        QuotaKind.Custom => [new([account.Path], a => Custom(a[0]!.Value, account))],
        _ => [],
    };

    // ---------------------------------------------------------------- parsers

    internal static QuotaReading Sub2Api(JsonElement r)
    {
        if (Get(r, "mode") is null && Get(r, "remaining") is null && Get(r, "isValid") is null)
            throw Unexpected();
        if (Get(r, "isValid") is { ValueKind: JsonValueKind.False })
            throw new QuotaException("密钥已失效");
        string unit = Text(r, "unit") ?? "USD";
        var meters = new List<QuotaMeter>();
        if (Get(r, "quota") is { } quota)
            AddAmount(meters, "总额度", Number(quota, "used"), Number(quota, "limit"), unit);
        if (Get(r, "rate_limits") is { ValueKind: JsonValueKind.Array } limits)
        {
            foreach (var limit in limits.EnumerateArray())
            {
                string label = Text(limit, "window") switch { "5h" => "5 小时", "1d" => "每日", "7d" => "7 天", { } other => other, _ => "限额" };
                AddAmount(meters, label, Number(limit, "used"), Number(limit, "limit"), unit, Time(limit, "reset_at"));
            }
        }
        if (Get(r, "subscription") is { } sub)
        {
            foreach (var (label, name) in new[] { ("每日", "daily"), ("每周", "weekly"), ("每月", "monthly") })
                AddAmount(meters, label, Number(sub, name + "_usage_usd"), Number(sub, name + "_limit_usd"), "USD");
        }
        // -1 stands for "unlimited"; with meters the number is only their remainder again.
        decimal? balance = Number(r, "balance") ?? (meters.Count == 0 && Number(r, "remaining") is >= 0 and var left ? left : null);
        string note = Text(r, "status") switch { "quota_exhausted" => "额度已用完", "expired" => "密钥已过期", _ => "" };
        string plan = Text(r, "planName") ?? "";
        if (meters.Count == 0 && balance is null && note == "")
            note = "不限额";
        return new(meters, balance, unit, plan == "钱包余额" ? "" : plan, note);
    }

    internal static QuotaReading NewApi(JsonElement subscription, JsonElement usage)
    {
        decimal limit = Number(subscription, "hard_limit_usd") ?? throw Unexpected();
        decimal used = (Number(usage, "total_usage") ?? throw Unexpected()) / 100;
        if (limit >= 1_000_000) // how these gateways say "unlimited"
            return new([], null, "USD", "", $"不限额，已用 {QuotaText.Money(used, "USD")}");
        var meters = new List<QuotaMeter>();
        AddAmount(meters, "总额度", used, limit, "USD");
        return new(meters, Math.Max(0, limit - used), "USD");
    }

    internal static QuotaReading PlainBalance(JsonElement r) =>
        new([], Number(r, "balance") ?? Number(r, "data.balance") ?? throw Unexpected(), Text(r, "unit") ?? Text(r, "currency") ?? "USD");

    internal static QuotaReading DeepSeek(JsonElement r)
    {
        if (Get(r, "balance_infos") is not { ValueKind: JsonValueKind.Array } infos || infos.GetArrayLength() == 0)
            throw Unexpected();
        // Currencies are never added up: show the one with money in it, mention the other.
        var all = infos.EnumerateArray().Select(i => (Amount: Number(i, "total_balance") ?? throw Unexpected(), Unit: Text(i, "currency") ?? ""))
            .OrderByDescending(i => i.Amount > 0).ToList();
        string note = string.Join("，", all.Skip(1).Where(i => i.Amount != 0).Select(i => "另有 " + QuotaText.Money(i.Amount, i.Unit)));
        if (note == "" && Get(r, "is_available") is { ValueKind: JsonValueKind.False })
            note = "余额不足，无法调用";
        return new([], all[0].Amount, all[0].Unit, "", note);
    }

    internal static QuotaReading Moonshot(JsonElement r, string baseUrl) =>
        new([], Number(r, "data.available_balance") ?? throw Unexpected(), baseUrl.TrimEnd('/').EndsWith(".cn", StringComparison.OrdinalIgnoreCase) ? "CNY" : "USD");

    internal static QuotaReading OpenRouter(JsonElement credits, JsonElement? key)
    {
        decimal total = Number(credits, "data.total_credits") ?? throw Unexpected();
        decimal used = Number(credits, "data.total_usage") ?? throw Unexpected();
        var meters = new List<QuotaMeter>();
        if (key is { } k && Number(k, "data.limit") is > 0 and var limit && Number(k, "data.limit_remaining") is { } left)
            AddAmount(meters, "密钥限额", limit - left, limit, "USD");
        return new(meters, total - used, "USD");
    }

    internal static QuotaReading SiliconFlow(JsonElement r) => new([], Number(r, "data.totalBalance") ?? throw Unexpected(), "USD");

    internal static QuotaReading ZAi(JsonElement r)
    {
        if (Get(r, "data.limits") is not { ValueKind: JsonValueKind.Array } limits)
            throw new QuotaException(Get(r, "success") is { ValueKind: JsonValueKind.False } ? "没有可用的 Coding Plan 或密钥无效" : "返回内容无法识别");
        var meters = new List<QuotaMeter>();
        foreach (var limit in limits.EnumerateArray())
        {
            string? type = Text(limit, "type");
            if (type is not ("TOKENS_LIMIT" or "CREDIT_LIMIT" or "TIME_LIMIT"))
                continue;
            decimal? total = Number(limit, "usage"), used = Number(limit, "currentValue") ?? total - Number(limit, "remaining");
            double? share = total > 0 && used is not null ? (double)(used.Value / total.Value) : (double?)Number(limit, "percentage") / 100;
            if (share is null)
                continue;
            int number = (int)(Number(limit, "number") ?? 1);
            string label = type == "TIME_LIMIT" ? "MCP 每月" : (int)(Number(limit, "unit") ?? 0) switch
            {
                3 => $"{number} 小时",
                1 => number == 7 ? "每周" : $"{number} 天",
                6 => number == 1 ? "每周" : $"{number} 周",
                5 => $"{number} 分钟",
                _ => "套餐额度",
            };
            meters.Add(new(label, Math.Clamp(share.Value, 0, 1), Epoch(Number(limit, "nextResetTime"), milliseconds: true)));
        }
        return meters.Count > 0 ? new(meters, Plan: Text(r, "data.planName") ?? Text(r, "data.level") ?? "") : throw Unexpected();
    }

    internal static QuotaReading KimiCode(JsonElement r)
    {
        var meters = new List<QuotaMeter>();
        if (Get(r, "limits") is { ValueKind: JsonValueKind.Array } limits)
        {
            foreach (var limit in limits.EnumerateArray())
            {
                decimal length = Number(limit, "window.duration") ?? 0;
                string unit = Text(limit, "window.timeUnit") ?? "";
                decimal minutes = unit.Contains("HOUR") ? length * 60 : unit.Contains("DAY") ? length * 1440 : length;
                if (Get(limit, "detail") is { } detail)
                    AddCount(meters, Window(minutes), detail);
            }
        }
        if (Get(r, "usage") is { } usage)
            AddCount(meters, "每周", usage);
        return meters.Count > 0 ? new(meters) : throw Unexpected();

        static void AddCount(List<QuotaMeter> meters, string label, JsonElement e)
        {
            if (Number(e, "limit") is not { } limit || limit <= 0)
                return;
            if ((Number(e, "used") ?? limit - Number(e, "remaining")) is { } used)
                meters.Add(new(label, (double)Math.Clamp(used / limit, 0, 1), Time(e, "resetTime") ?? Time(e, "reset_at")));
        }
    }

    internal static QuotaReading LiteLlm(JsonElement r)
    {
        decimal spend = Number(r, "info.spend") ?? throw Unexpected();
        var meters = new List<QuotaMeter>();
        AddAmount(meters, "预算", spend, Number(r, "info.max_budget"), "USD", Time(r, "info.budget_reset_at"));
        return new(meters, Note: meters.Count == 0 ? $"未设预算，已用 {QuotaText.Money(spend, "USD")}" : "");
    }

    /// <summary>Result of account/rateLimits/read of the Codex app server.</summary>
    internal static QuotaReading Codex(JsonElement r)
    {
        var limits = Get(r, "rateLimits") ?? throw Unexpected();
        var meters = new List<QuotaMeter>();
        foreach (var name in new[] { "primary", "secondary" })
        {
            if (Get(limits, name) is { } window && Number(window, "usedPercent") is { } used)
                meters.Add(new(Window(Number(window, "windowDurationMins") ?? 0), (double)Math.Clamp(used / 100, 0, 1), Epoch(Number(window, "resetsAt"), milliseconds: false)));
        }
        decimal? credits = Get(limits, "credits.hasCredits") is { ValueKind: JsonValueKind.True } ? Number(limits, "credits.balance") : null;
        if (meters.Count == 0 && credits is null)
            throw new QuotaException("Codex 没有返回订阅额度，请确认已用 ChatGPT 账号登录");
        return new(meters, credits, credits is null ? "" : "点数", Text(limits, "planType") ?? "");
    }

    /// <summary>Output of agy usage --json: one group per model family with a 5-hour and a weekly bucket.</summary>
    internal static QuotaReading Antigravity(JsonElement r)
    {
        if ((Get(r, "command.data.groups") ?? Get(r, "groups")) is not { ValueKind: JsonValueKind.Array } groups)
            throw new QuotaException("Antigravity 没有返回额度，请运行 agy login 登录或更新到 1.5.22 以上");
        var meters = new List<QuotaMeter>();
        foreach (var group in groups.EnumerateArray())
        {
            if (Get(group, "buckets") is not { ValueKind: JsonValueKind.Array } buckets)
                continue;
            string name = Text(group, "name") ?? "";
            name = name.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ? "Gemini" : name.Replace(" and ", " / ").Replace(" models", "");
            foreach (var bucket in buckets.EnumerateArray())
            {
                if (Number(bucket, "remaining_fraction") is not { } left)
                    continue; // unknown is not the same as empty
                string label = Text(bucket, "window") switch { "5h" => "5 小时", "weekly" => "每周", { } other => other, _ => "额度" };
                meters.Add(new(label, (double)Math.Clamp(1 - left, 0, 1), Time(bucket, "reset_time") is { Year: > 1971 } reset ? reset : null, Group: name));
            }
        }
        return meters.Count > 0 ? new(meters.OrderByDescending(m => m.Group == "Gemini").ThenBy(m => m.Label != "5 小时").ToList()) : throw Unexpected();
    }

    /// <summary>What the status line script stored (see <see cref="ClaudeStatusLine"/>).</summary>
    internal static QuotaReading Claude(JsonElement r, DateTimeOffset now)
    {
        var meters = new List<QuotaMeter>();
        foreach (var (name, label) in new[] { ("five_hour", "5 小时"), ("seven_day", "每周") })
        {
            // Once a window has been reset nothing is known about the new one until Claude Code is used again.
            if (Number(r, name + ".used_percentage") is { } used && Epoch(Number(r, name + ".resets_at"), milliseconds: false) is var reset && !(reset <= now))
                meters.Add(new(label, (double)Math.Clamp(used / 100, 0, 1), reset));
        }
        var captured = Epoch(Number(r, "captured_at"), milliseconds: false);
        string note = meters.Count == 0 ? "上次的额度窗口已重置，下次使用 Claude Code 时更新"
            : captured is { } at && now - at > TimeSpan.FromMinutes(15) ? $"数据截至 {at.ToLocalTime():M月d日 H:mm}" : "";
        return new(meters, Note: note);
    }

    internal static QuotaReading Custom(JsonElement r, QuotaAccount account)
    {
        decimal? Field(string path) => path.Length == 0 ? null : Number(r, path) ?? throw new QuotaException($"返回内容中没有数字字段 {path}");
        decimal? remaining = Field(account.RemainingField), used = Field(account.UsedField), limit = Field(account.LimitField);
        if (remaining is null && used is null)
            throw new QuotaException("请至少填写剩余或已用字段");
        var meters = new List<QuotaMeter>();
        AddAmount(meters, "额度", used ?? limit - remaining, limit, account.Unit);
        return new(meters, remaining ?? limit - used, account.Unit, Note: remaining is null && limit is null ? $"已用 {QuotaText.Money(used!.Value, account.Unit)}" : "");
    }

    // ---------------------------------------------------------------- JSON helpers

    private static QuotaException Unexpected() => new("返回内容无法识别");

    private static string Window(decimal minutes) => minutes switch
    {
        <= 0 => "限额",
        < 60 => $"{minutes:0} 分钟",
        < 1440 => $"{minutes / 60:0.#} 小时",
        10080 => "每周",
        >= 40000 and <= 45000 => "每月",
        _ => $"{minutes / 1440:0.#} 天",
    };

    private static void AddAmount(List<QuotaMeter> meters, string label, decimal? used, decimal? limit, string unit, DateTimeOffset? reset = null)
    {
        if (used is { } u && limit is > 0 and var l)
            meters.Add(new(label, (double)Math.Clamp(u / l, 0, 1), reset, u, l, unit));
    }

    /// <summary>Follows a dotted path; numbers index arrays. Null when anything on the way is missing or null.</summary>
    internal static JsonElement? Get(JsonElement element, string path)
    {
        foreach (var part in path.Split('.'))
        {
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(part, out var child))
                element = child;
            else if (element.ValueKind == JsonValueKind.Array && int.TryParse(part, out int index) && index >= 0 && index < element.GetArrayLength())
                element = element[index];
            else
                return null;
        }
        return element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : element;
    }

    internal static decimal? Number(JsonElement element, string path) => Get(element, path) switch
    {
        { ValueKind: JsonValueKind.Number } n when n.TryGetDecimal(out var value) => value,
        { ValueKind: JsonValueKind.String } s when decimal.TryParse(s.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) => value,
        _ => null,
    };

    private static string? Text(JsonElement element, string path) =>
        Get(element, path) is { ValueKind: JsonValueKind.String } s && s.GetString() is { Length: > 0 } text ? text[..Math.Min(text.Length, 60)] : null;

    private static DateTimeOffset? Time(JsonElement element, string path) =>
        Get(element, path) is { ValueKind: JsonValueKind.String } s &&
        DateTimeOffset.TryParse(s.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    private static DateTimeOffset? Epoch(decimal? value, bool milliseconds)
    {
        if (value is not { } v || v <= 0)
            return null;
        long seconds = (long)(milliseconds ? v / 1000 : v);
        return seconds < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }
}
