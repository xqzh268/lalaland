using Microsoft.Win32;

namespace LaLaLand.Services;

/// <summary>Launch-at-login via the per-user Run key.</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LaLaLand";

    public static string? RegisteredPath
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            if (key?.GetValue(ValueName) is not string raw)
                return null;
            var trimmed = raw.Trim();
            if (trimmed.StartsWith('"'))
            {
                int end = trimmed.IndexOf('"', 1);
                return end > 1 ? trimmed[1..end] : trimmed.Trim('"');
            }
            return trimmed;
        }
    }

    public static bool IsEnabled =>
        RegisteredPath is { Length: > 0 } registered &&
        Environment.ProcessPath is { Length: > 0 } current &&
        string.Equals(registered, current, StringComparison.OrdinalIgnoreCase);

    public static bool IsPathStale => RegisteredPath is { Length: > 0 } && !IsEnabled;

    public static void RepairIfStale()
    {
        if (!IsPathStale || RegisteredPath is not { Length: > 0 } stale ||
            Environment.ProcessPath is not { Length: > 0 } current || File.Exists(stale))
            return;
        try
        {
            SetEnabled(true);
            Log.Info($"Repaired stale startup path: {stale} -> {current}");
        }
        catch (Exception ex)
        {
            Log.Error("Repairing stale startup path failed", ex);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
