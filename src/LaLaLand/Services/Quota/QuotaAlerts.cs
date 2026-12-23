namespace LaLaLand.Services.Quota;

/// <summary>Decides when a low allowance is worth a message: once per level, and once more when it has been refilled.</summary>
public static class QuotaAlerts
{
    public const double Critical = 0.05;

    /// <param name="levels">Remembered state per account and meter (1 = low, 2 = nearly empty); updated in place.</param>
    public static List<string> Evaluate(Dictionary<string, int> levels, QuotaAccount account, QuotaReading reading, double warnAt)
    {
        var messages = new List<string>();
        foreach (var meter in reading.Meters)
        {
            string key = account.Id + "|" + meter.FullLabel;
            int before = levels.GetValueOrDefault(key);
            int now = meter.Left <= Critical ? 2 : meter.Left <= warnAt ? 1 : 0;
            // Usage hovering around a limit must not alternate between "low" and "refilled".
            if (now < before && meter.Left < warnAt + 0.1)
                continue;
            if (now > before)
                messages.Add(meter.Left <= 0 ? $"{account.Name} {meter.FullLabel}额度已用完" : $"{account.Name} {meter.FullLabel}额度剩余 {QuotaText.Percent(meter.Left)}");
            else if (before > 0 && now == 0)
                messages.Add($"{account.Name} {meter.FullLabel}额度已恢复");
            if (now == 0) levels.Remove(key);
            else levels[key] = now;
        }
        return messages;
    }
}
