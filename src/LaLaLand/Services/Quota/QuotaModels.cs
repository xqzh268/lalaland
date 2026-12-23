using System.Globalization;
using System.Text.Json.Serialization;

namespace LaLaLand.Services.Quota;

public enum QuotaKind
{
    /// <summary>API relay; the usual interfaces are tried in turn (sub2api, New API / One API, /user/balance).</summary>
    Relay,
    DeepSeek,
    Moonshot,
    OpenRouter,
    SiliconFlow,
    /// <summary>GLM Coding Plan.</summary>
    ZAi,
    KimiCode,
    LiteLlm,
    /// <summary>Asks the installed Codex CLI, which uses its own login.</summary>
    Codex,
    /// <summary>Any JSON endpoint; the user names the fields.</summary>
    Custom,
    /// <summary>Claude plan, through Claude Code's status line.</summary>
    Claude,
    /// <summary>Google AI plan, through the Antigravity CLI.</summary>
    Antigravity,
}

public sealed class QuotaAccount
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public QuotaKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    /// <summary>API key encrypted for this Windows user (see <see cref="SecretProtector"/>).</summary>
    public string ProtectedKey { get; set; } = "";

    // Custom endpoints: path below the base URL and dotted field names, e.g. data.balance
    public string Path { get; set; } = "";
    public string RemainingField { get; set; } = "";
    public string UsedField { get; set; } = "";
    public string LimitField { get; set; } = "";
    public string Unit { get; set; } = "";
}

/// <summary>One allowance that fills up, e.g. the 5-hour window.</summary>
public sealed record QuotaMeter(string Label, double Used, DateTimeOffset? ResetsAt = null, decimal? UsedAmount = null, decimal? Limit = null, string Unit = "", string Group = "")
{
    [JsonIgnore] public string FullLabel => Group.Length > 0 ? $"{Group} {Label}" : Label;
    /// <summary>Share left, 0 – 1.</summary>
    [JsonIgnore] public double Left => Math.Clamp(1 - Used, 0, 1);
}

/// <param name="Balance">Prepaid money or credits left, as reported by the service.</param>
public sealed record QuotaReading(IReadOnlyList<QuotaMeter> Meters, decimal? Balance = null, string Unit = "", string Plan = "", string Note = "")
{
    /// <summary>The allowance that runs out first.</summary>
    [JsonIgnore] public QuotaMeter? Tightest => Meters.MinBy(m => m.Left);
}

/// <summary>A failure whose message can be shown as it is: never contains the key or the response.</summary>
public class QuotaException(string message) : Exception(message);

/// <summary>The host did not answer at all.</summary>
public sealed class QuotaConnectionException(string message) : QuotaException(message);

public static class QuotaText
{
    public static string Money(decimal amount, string unit)
    {
        string number = Math.Round(amount, 2, MidpointRounding.ToZero).ToString("#,0.00", CultureInfo.InvariantCulture);
        return unit.ToUpperInvariant() switch
        {
            "USD" or "$" => "$" + number,
            "CNY" or "RMB" or "¥" => "¥" + number,
            "" => number,
            _ => $"{number} {unit}",
        };
    }

    public static string Percent(double share) => $"{Math.Floor(share * 100 + 0.0001):0}%";

    /// <summary>2h45m, 4d17h: for places without room for words.</summary>
    public static string Short(TimeSpan left) => left.TotalDays >= 1 ? $"{(int)left.TotalDays}d{left.Hours}h"
        : left.TotalHours >= 1 ? $"{(int)left.TotalHours}h{left.Minutes:00}m" : $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))}m";

    public static string Until(DateTimeOffset at, DateTimeOffset now)
    {
        var left = at - now;
        if (left <= TimeSpan.Zero) return "即将重置";
        if (left.TotalDays >= 1) return $"{(int)left.TotalDays} 天 {left.Hours} 小时后重置";
        if (left.TotalHours >= 1) return $"{(int)left.TotalHours} 小时 {left.Minutes} 分后重置";
        return $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} 分钟后重置";
    }
}
