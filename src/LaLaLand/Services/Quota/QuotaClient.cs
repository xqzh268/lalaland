using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace LaLaLand.Services.Quota;

/// <summary>
/// Reads usage over HTTP. The key goes to the configured host only: redirects are not followed, and neither keys nor
/// response bodies ever reach a log or an error message.
/// </summary>
public sealed class QuotaClient(HttpMessageHandler? handler = null)
{
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 2 * 1024 * 1024, // some relays attach usage statistics
    };

    public async Task<QuotaReading> FetchAsync(QuotaAccount account, string key, CancellationToken token)
    {
        string root = Root(account.BaseUrl);
        QuotaException? first = null;
        foreach (var query in QuotaProviders.Queries(account, DateTimeOffset.UtcNow))
        {
            try
            {
                var answers = new JsonElement?[query.Paths.Length];
                for (int i = 0; i < answers.Length; i++)
                {
                    try { answers[i] = await GetAsync(root + (query.Paths[i].StartsWith('/') ? "" : "/") + query.Paths[i], key, token); }
                    catch (QuotaException) when (i >= answers.Length - query.Optional) { }
                }
                return query.Parse(answers);
            }
            catch (QuotaException ex)
            {
                // The first interface usually names the real problem (a rejected key); the others are only guesses.
                first ??= ex;
                if (ex is QuotaConnectionException)
                    break; // the host is unreachable: no point in trying other paths
            }
        }
        throw first ?? new QuotaException("不支持的服务类型");
    }

    /// <summary>Scheme, host and path without a trailing slash or API version.</summary>
    public static string Root(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0)
            throw new QuotaException("地址无效，应以 https:// 开头");
        string root = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        foreach (var suffix in new[] { "/v1", "/anthropic" })
            if (root.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                root = root[..^suffix.Length];
        return root;
    }

    private async Task<JsonElement> GetAsync(string url, string key, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        try
        {
            if (key.Length > 0)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        catch (FormatException) { throw new QuotaException("密钥包含无效字符"); }
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("LaLaLand");
        try
        {
            using var response = await _http.SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
                throw new QuotaException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "密钥无效或没有查询权限",
                    HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => "该服务没有提供用量接口",
                    HttpStatusCode.TooManyRequests => "查询过于频繁，稍后再试",
                    >= HttpStatusCode.InternalServerError => $"服务暂时不可用（{(int)response.StatusCode}）",
                    _ => $"查询失败（{(int)response.StatusCode}）",
                });
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            return document.RootElement.Clone();
        }
        catch (JsonException) { throw new QuotaException("返回内容不是 JSON，请检查地址"); }
        catch (HttpRequestException) { throw new QuotaConnectionException("无法连接，请检查网络或地址"); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new QuotaConnectionException("连接超时"); }
    }
}
