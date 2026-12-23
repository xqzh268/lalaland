using System.Text.Json;

namespace LaLaLand.Services.Quota;

/// <summary>Asks the installed Codex CLI for the limits of its own login (app-server, JSON lines over stdio).</summary>
public static class CodexQuota
{
    public static async Task<QuotaReading> FetchAsync(CancellationToken token)
    {
        string path = LocalCli.Find("codex") ?? throw new QuotaException("没有找到 Codex 命令行");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var process = LocalCli.Start(path, "app-server", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        try
        {
            await SendAsync("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"lalaland","title":"LaLaLand","version":"1"},"capabilities":null}}""");
            await ReadAsync(1);
            await SendAsync("""{"method":"initialized"}""");
            await SendAsync("""{"id":2,"method":"account/rateLimits/read"}""");
            return QuotaProviders.Codex(await ReadAsync(2));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new QuotaException("Codex 没有及时响应"); }
        catch (IOException) { throw new QuotaException("Codex 提前退出"); }
        finally
        {
            LocalCli.Kill(process);
        }

        async Task SendAsync(string line)
        {
            await process.StandardInput.WriteLineAsync(line.AsMemory(), timeout.Token);
            await process.StandardInput.FlushAsync(timeout.Token);
        }

        async Task<JsonElement> ReadAsync(int id)
        {
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                JsonElement message;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    message = document.RootElement.Clone();
                }
                catch (JsonException) { continue; }
                if (message.ValueKind != JsonValueKind.Object || QuotaProviders.Number(message, "id") != id)
                    continue; // notification
                return QuotaProviders.Get(message, "result") ?? throw new QuotaException("Codex 无法查询额度，请确认已用 ChatGPT 账号登录");
            }
            throw new QuotaException("Codex 提前退出");
        }
    }
}
