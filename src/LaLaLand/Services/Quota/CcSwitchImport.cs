using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LaLaLand.Services.Quota;

/// <param name="Key">Plain key; stays in memory until the user picks the entry.</param>
public sealed record CcSwitchEntry(string Name, QuotaKind Kind, string BaseUrl, string Key);

/// <summary>
/// Reads the services configured in CC Switch, only when the user asks for it. The database is opened read-only with
/// the SQLite that ships with Windows.
/// </summary>
public static class CcSwitchImport
{
    public static string DatabasePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cc-switch", "cc-switch.db");

    public static List<CcSwitchEntry> Load(string path)
    {
        var entries = new List<CcSwitchEntry>();
        foreach (var row in Query(path, "SELECT name, settings_config FROM providers WHERE category IS NOT 'official' ORDER BY app_type, sort_index", 2))
        {
            if (Extract(row[0], row[1]) is { } entry && !entries.Any(e => e.BaseUrl == entry.BaseUrl && e.Key == entry.Key))
                entries.Add(entry); // the same key is often used for several tools
        }
        return entries;
    }

    /// <summary>Null when the entry has no address or key of its own.</summary>
    internal static CcSwitchEntry? Extract(string name, string config)
    {
        try
        {
            using var document = JsonDocument.Parse(config);
            var root = document.RootElement;
            string? Read(params string[] paths) => paths.Select(p => QuotaProviders.Get(root, p))
                .Where(e => e is { ValueKind: JsonValueKind.String }).Select(e => e!.Value.GetString()).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));

            string toml = Read("config") ?? "";
            string? url = Read("env.ANTHROPIC_BASE_URL", "env.GOOGLE_GEMINI_BASE_URL", "options.baseURL", "baseURL") ?? Toml(toml, "base_url");
            string? key = Read("env.ANTHROPIC_AUTH_TOKEN", "env.ANTHROPIC_API_KEY", "env.GEMINI_API_KEY", "auth.OPENAI_API_KEY", "options.apiKey")
                ?? Toml(toml, "api_key") ?? Toml(toml, "experimental_bearer_token");
            if (url is null || key is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return null;
            string baseUrl = QuotaClient.Root(url);
            var kind = Guess(uri.Host);
            // Known services report usage on their main host whatever path the tool uses.
            if (kind != QuotaKind.Relay)
                baseUrl = uri.GetLeftPart(UriPartial.Authority);
            return new(name, kind, baseUrl, key.Trim());
        }
        catch (Exception ex) when (ex is JsonException or QuotaException)
        {
            return null;
        }
    }

    internal static QuotaKind Guess(string host)
    {
        bool On(string domain) => host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
        return On("deepseek.com") ? QuotaKind.DeepSeek
            : On("moonshot.cn") || On("moonshot.ai") ? QuotaKind.Moonshot
            : On("openrouter.ai") ? QuotaKind.OpenRouter
            : On("siliconflow.com") ? QuotaKind.SiliconFlow
            : On("bigmodel.cn") || On("z.ai") ? QuotaKind.ZAi
            : On("kimi.com") ? QuotaKind.KimiCode
            : QuotaKind.Relay;
    }

    private static string? Toml(string text, string key)
    {
        var match = Regex.Match(text, $"^\\s*{key}\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.Multiline);
        return match.Success ? match.Groups[1].Value : null;
    }

    // ---------------------------------------------------------------- winsqlite3

    private const int Row = 100, Done = 101, OpenReadOnly = 1;

    private static List<string[]> Query(string path, string sql, int columns)
    {
        IntPtr db = IntPtr.Zero, statement = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(path, out db, OpenReadOnly, IntPtr.Zero) != 0)
                throw new IOException("CC Switch database cannot be opened");
            sqlite3_busy_timeout(db, 2000);
            if (sqlite3_prepare_v2(db, sql, -1, out statement, IntPtr.Zero) != 0)
                throw new IOException("CC Switch database has an unknown layout");
            var rows = new List<string[]>();
            int state;
            while ((state = sqlite3_step(statement)) == Row)
                rows.Add(Enumerable.Range(0, columns).Select(i => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, i)) ?? "").ToArray());
            return state == Done ? rows : throw new IOException("CC Switch database cannot be read");
        }
        finally
        {
            if (statement != IntPtr.Zero) sqlite3_finalize(statement);
            if (db != IntPtr.Zero) sqlite3_close(db);
        }
    }

    [DllImport("winsqlite3.dll")] private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3.dll")] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_close(IntPtr db);
}
