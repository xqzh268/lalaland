using System.Text.Json;

namespace LaLaLand.Services.Quota;

/// <summary>
/// Google AI plans: runs the documented <c>agy usage --json</c> of the installed Antigravity CLI, which uses its own
/// login. It sends no prompt and uses no quota.
/// </summary>
public static class AntigravityQuota
{
    public static async Task<QuotaReading> FetchAsync(CancellationToken token)
    {
        string path = LocalCli.Find("agy", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin"))
            ?? throw new QuotaException("没有找到 Antigravity 命令行（agy）");
        string directory = Directory.CreateTempSubdirectory("LaLaLand-agy-").FullName; // no project for it to look at
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            using var process = LocalCli.Start(path, "usage --json", directory, ("AGY_CLI_DISABLE_AUTO_UPDATE", "true"));
            try
            {
                process.StandardInput.Close();
                string output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                using var document = JsonDocument.Parse(output);
                return QuotaProviders.Antigravity(document.RootElement);
            }
            finally { LocalCli.Kill(process); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new QuotaException("Antigravity 没有及时响应"); }
        catch (JsonException) { throw new QuotaException("Antigravity 没有返回额度，请运行 agy login 登录或更新到 1.5.22 以上"); }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }
}
