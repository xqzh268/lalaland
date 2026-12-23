using System.Text;
using System.Text.Json;

namespace LaLaLand.Services.Quota;

/// <summary>
/// Claude plans. Claude Code hands the limits of a signed-in subscription to its status line command (documented), so
/// a small script stores just those numbers for LaLaLand. No Claude credentials are read. The user's Claude Code
/// settings are only touched by <see cref="Install"/> and <see cref="Uninstall"/>, and only by this one entry.
/// </summary>
public sealed class ClaudeStatusLine(string claudeDirectory, string dataDirectory)
{
    private const string ScriptName = "claude-statusline.ps1", DataName = "claude-usage.json";

    private const string Script = """
        # Written by LaLaLand. Claude Code runs this as its status line and passes session data on stdin.
        # Only the subscription limits (percentages and reset times) are kept, in claude-usage.json next to this file.
        $ErrorActionPreference = 'Stop'
        try {
            $reader = New-Object IO.StreamReader([Console]::OpenStandardInput(), (New-Object Text.UTF8Encoding($false)))
            $limits = ($reader.ReadToEnd() | ConvertFrom-Json).rate_limits
            if (!$limits) { exit 0 }
            $result = [ordered]@{ captured_at = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() }
            $text = @()
            foreach ($window in @(@('five_hour', '5h'), @('seven_day', '7d'))) {
                $value = $limits.($window[0])
                if ($value -and $null -ne $value.used_percentage) {
                    $result[$window[0]] = @{ used_percentage = [double]$value.used_percentage; resets_at = $value.resets_at }
                    $text += '{0} {1}% left' -f $window[1], [Math]::Max(0, [Math]::Floor(100 - [double]$value.used_percentage))
                }
            }
            if ($text.Count -eq 0) { exit 0 }
            $target = Join-Path $PSScriptRoot 'claude-usage.json'
            $temporary = "$target.$PID.tmp"
            [IO.File]::WriteAllText($temporary, ($result | ConvertTo-Json -Compress))
            Move-Item -LiteralPath $temporary -Destination $target -Force
            [Console]::Out.Write($text -join ' | ')
        } catch { exit 0 }
        """;

    public string SettingsPath => Path.Combine(claudeDirectory, "settings.json");
    private string ScriptPath => Path.Combine(dataDirectory, ScriptName);

    public static string DefaultDirectory => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } custom
        ? custom : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    // Forward slashes: Claude Code runs the command through Git Bash when that is installed.
    private string Entry => "\"statusLine\": " + JsonSerializer.Serialize(new
    {
        type = "command",
        command = $"powershell -NoProfile -ExecutionPolicy Bypass -File \"{ScriptPath.Replace('\\', '/')}\"",
    }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public bool IsInstalled => CurrentCommand() is { } command && command.Contains(ScriptName);

    /// <summary>Adds the status line. Everything else in the file stays byte for byte as it is.</summary>
    public void Install()
    {
        string? text = ReadSettings();
        if (CurrentCommand(text) is { } command && !command.Contains(ScriptName))
            throw new QuotaException("Claude Code 已有自定义状态栏，未作修改");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(ScriptPath, Script);
        if (CurrentCommand(text) is not null)
            return;
        string updated;
        if (string.IsNullOrWhiteSpace(text))
        {
            updated = "{\n  " + Entry + "\n}\n";
        }
        else
        {
            int brace = text.IndexOf('{');
            bool empty = !JsonDocument.Parse(text, Lenient).RootElement.EnumerateObject().Any();
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            updated = text[..(brace + 1)] + newline + "  " + Entry + (empty ? newline : ",") + text[(brace + 1)..];
        }
        if (CurrentCommand(updated) is not { } check || !check.Contains(ScriptName))
            throw new QuotaException("无法安全地修改 Claude Code 配置，未作修改");
        Directory.CreateDirectory(claudeDirectory);
        if (text is not null)
            File.Copy(SettingsPath, SettingsPath + ".lalaland-backup", overwrite: true);
        File.WriteAllText(SettingsPath, updated, new UTF8Encoding(false));
    }

    /// <summary>Takes the entry out again. False when it was edited since and has to be removed by hand.</summary>
    public bool Uninstall()
    {
        string? text = ReadSettings();
        bool removed = true;
        if (text is not null && CurrentCommand(text) is { } command && command.Contains(ScriptName))
        {
            string updated = text;
            foreach (var newline in new[] { "\r\n", "\n" })
                foreach (var end in new[] { ",", newline })
                    updated = updated.Replace(newline + "  " + Entry + end, end == "," ? "" : newline);
            removed = updated != text && Valid(updated) && CurrentCommand(updated) is null;
            if (removed)
                File.WriteAllText(SettingsPath, updated, new UTF8Encoding(false));
        }
        if (removed)
        {
            File.Delete(ScriptPath);
            File.Delete(Path.Combine(dataDirectory, DataName));
        }
        return removed;
    }

    public QuotaReading Read(DateTimeOffset now)
    {
        string path = Path.Combine(dataDirectory, DataName);
        if (!IsInstalled)
            throw new QuotaException("Claude Code 状态栏未连接，请编辑此服务并保存以重新连接（切换 CC Switch 配置可能会清除它）");
        if (!File.Exists(path))
            throw new QuotaException("等待数据：请用订阅账号在 Claude Code 中发送一条消息");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return QuotaProviders.Claude(document.RootElement, now);
    }

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private string? ReadSettings() => File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : null;

    private string? CurrentCommand()
    {
        try { return CurrentCommand(ReadSettings()); }
        catch (Exception ex) when (ex is QuotaException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The configured status line command ("" for one without a command), or null when there is none.</summary>
    private static string? CurrentCommand(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            using var document = JsonDocument.Parse(text, Lenient);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new QuotaException("Claude Code 的 settings.json 格式无法识别，未作修改");
            if (QuotaProviders.Get(document.RootElement, "statusLine") is not { } line)
                return null;
            return QuotaProviders.Get(line, "command") is { ValueKind: JsonValueKind.String } command ? command.GetString() : "";
        }
        catch (JsonException) { throw new QuotaException("Claude Code 的 settings.json 格式无法识别，未作修改"); }
    }

    private static bool Valid(string text)
    {
        try { JsonDocument.Parse(text, Lenient).Dispose(); return true; }
        catch (JsonException) { return false; }
    }
}
