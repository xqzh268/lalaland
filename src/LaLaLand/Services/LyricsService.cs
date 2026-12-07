using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LaLaLand.Models;

namespace LaLaLand.Services;

public enum LyricPreference { Balanced, PreferWordTiming, PreferTranslation }

public sealed record LyricLookupOptions(
    bool Netease = true,
    bool QqMusic = true,
    bool Lrclib = true,
    bool Kugou = true,
    LyricPreference Preference = LyricPreference.Balanced);

public sealed record LyricCandidateOption(
    string Source,
    string Title,
    string Artist,
    TimeSpan Duration,
    double Score,
    bool HasWordTiming,
    bool IsSynced,
    bool HasTranslation,
    bool HasRomaji,
    string Preview,
    string? Lrc,
    string? Translation,
    string? Yrc,
    string? Romaji,
    string ProviderId);

public sealed record LocalLyricsSummary(string Key, string FileName, string? Title, string? Artist);

/// <summary>Bounded multi-provider lookup, recording-specific cache and explicit local overrides.</summary>
public sealed partial class LyricsService
{
    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private const int CacheVersion = 5;
    private sealed record CacheEntry(string Source, string? Lrc, string? Translation, string? Yrc,
        double Score, string Title, string Artist, double Duration, string Id, int Version = CacheVersion, string? Romaji = null);
    private sealed record Candidate(string Source, string? Lrc, string? Translation, string? Yrc,
        double Score, string Title, string Artist, TimeSpan Duration, string Id, string? Romaji = null);
    private sealed record LocalEntry(string? Lrc, string? Yrc, string FileName, string? Title = null, string? Artist = null);

    public LyricLookupOptions Options { get; set; } = new();
    public event Action<TrackInfo?>? Changed;
    public string LastLookupMessage { get; private set; } = "";
    public string CacheDirectory => _cacheDir;

    public LyricsService(HttpClient? http = null, string? cacheDirectory = null)
    {
        _http = http ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        }) { Timeout = TimeSpan.FromSeconds(7) };
        if (http is null)
        {
            var version = typeof(LyricsService).Assembly.GetName().Version?.ToString(3) ?? "0.3";
            _http.DefaultRequestHeaders.UserAgent.ParseAdd($"LaLaLand/{version} (Windows desktop lyrics)");
        }
        _cacheDir = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LaLaLand", "lyrics");
    }

    public async Task<Lyrics> GetAsync(TrackInfo track, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        LastLookupMessage = "";
        if (TryReadLocal(track) is { } local)
            return local;
        var cachePath = Path.Combine(_cacheDir, CacheKey(track) + ".json");
        if (TryReadCache(cachePath) is { } cached)
        {
            var parsed = ToLyrics(new Candidate(cached.Source, cached.Lrc, cached.Translation, cached.Yrc,
                cached.Score, cached.Title, cached.Artist, TimeSpan.FromSeconds(cached.Duration), cached.Id, cached.Romaji));
            if (!parsed.IsEmpty) return parsed;
        }

        var options = Options;
        var tasks = new List<Task<(Candidate? Candidate, bool Failed)>>();
        if (options.Netease) tasks.Add(Lookup("网易云音乐", token => FromNeteaseAsync(track, token)));
        if (options.Lrclib) tasks.Add(Lookup("LRCLIB", token => FromLrclibAsync(track, token)));
        if (options.Kugou) tasks.Add(Lookup("酷狗音乐", token => FromKugouAsync(track, token)));
        if (options.QqMusic) tasks.Add(Lookup("QQ音乐", token => FromQqMusicAsync(track, token)));
        if (tasks.Count == 0)
        {
            LastLookupMessage = "已停用全部在线歌词来源；可在设置中开启或导入本地歌词";
            return Lyrics.Empty;
        }

        async Task<(Candidate? Candidate, bool Failed)> Lookup(string provider, Func<CancellationToken, Task<Candidate?>> fetch)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(8));
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try { return (await fetch(budget.Token), false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    Log.Info($"Lyrics {provider} timed out for {track.Title} · {track.Artist} ({track.Duration.TotalSeconds:F1}s)");
                    return (null, true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Error($"Lyrics {provider} unavailable for {track.Title} · {track.Artist} ({track.Duration.TotalSeconds:F1}s)", ex);
                    if (attempt > 0 || !IsTransient(ex)) return (null, true);
                    try { await Task.Delay(350, budget.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, true); }
                }
            }
            return (null, true);
        }

        var results = await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();
        var best = results.Where(r => r.Candidate is not null).Select(r => r.Candidate!)
            .Where(c => !ToLyrics(c).IsEmpty)
            // Identity confidence is worth more than the small timing-quality bonus.
            .OrderByDescending(c => c.Score + Quality(c, options.Preference)).FirstOrDefault();
        if (best is null)
        {
            // Never persist an outage or miss for days. A manual retry must always reach the providers.
            LastLookupMessage = results.Any(r => r.Failed)
                ? "部分歌词来源暂时不可用，未找到可靠匹配；可重试或导入本地歌词"
                : "未找到匹配的歌词；可重新搜索或导入本地LRC/YRC歌词";
            return Lyrics.Empty;
        }
        var entry = new CacheEntry(best.Source, best.Lrc, best.Translation, best.Yrc, best.Score,
            best.Title, best.Artist, best.Duration.TotalSeconds, best.Id, CacheVersion, best.Romaji);
        WriteJson(cachePath, entry);
        var lyrics = ToLyrics(best);
        Log.Info($"Lyrics matched: {best.Source}, score {best.Score:F2}, duration delta {(track.Duration - best.Duration).TotalSeconds:F1}s");
        return lyrics;
    }

    public async Task<IReadOnlyList<LyricCandidateOption>> SearchCandidatesAsync(TrackInfo track, string? customQuery, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var options = Options;
        var tasks = new List<Task<List<Candidate>>>();

        async Task<List<Candidate>> QueryProvider(string provider, Func<List<Candidate>, CancellationToken, Task> run)
        {
            var list = new List<Candidate>();
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(8));
            try { await run(list, budget.Token); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Log.Error($"Candidate search {provider} failed", ex); }
            return list;
        }

        if (options.Netease) tasks.Add(QueryProvider("网易云音乐", (list, token) => FromNeteaseAsync(track, token, customQuery, list)));
        if (options.Lrclib) tasks.Add(QueryProvider("LRCLIB", (list, token) => FromLrclibAsync(track, token, customQuery, list)));
        if (options.Kugou) tasks.Add(QueryProvider("酷狗音乐", (list, token) => FromKugouAsync(track, token, customQuery, list)));
        if (options.QqMusic) tasks.Add(QueryProvider("QQ音乐", (list, token) => FromQqMusicAsync(track, token, customQuery, list)));
        if (tasks.Count == 0) return [];

        var batches = await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<LyricCandidateOption>();
        foreach (var c in batches.SelectMany(b => b).OrderByDescending(c => c.Score + Quality(c, options.Preference)))
        {
            if (!seen.Add($"{c.Source}|{c.Id}")) continue;
            var parsed = ToLyrics(c);
            if (parsed.IsEmpty) continue;
            string preview = string.Join(" / ", parsed.Lines.Where(l => !l.IsInterlude && l.Text.Length > 0).Take(2).Select(l => l.Text));
            bool translated = parsed.Lines.Any(l => !string.IsNullOrWhiteSpace(l.Translation));
            output.Add(new LyricCandidateOption(c.Source, c.Title, c.Artist, c.Duration, c.Score,
                parsed.HasWordTiming, parsed.IsSynced, translated, parsed.HasRomaji,
                preview, c.Lrc, c.Translation, c.Yrc, c.Romaji, c.Id));
        }
        return output;
    }

    public void ApplyCandidate(TrackInfo track, LyricCandidateOption option)
    {
        var cachePath = Path.Combine(_cacheDir, CacheKey(track) + ".json");
        var entry = new CacheEntry(option.Source, option.Lrc, option.Translation, option.Yrc, option.Score,
            option.Title, option.Artist, option.Duration.TotalSeconds, option.ProviderId, CacheVersion, option.Romaji);
        WriteJson(cachePath, entry, throwOnFailure: true);
        Changed?.Invoke(track);
    }

    private static bool IsTransient(Exception exception) => exception is JsonException ||
        exception is HttpRequestException http && (http.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
            (int)http.StatusCode.Value >= 500);

    private static double Quality(Candidate candidate, LyricPreference preference = LyricPreference.Balanced)
    {
        var parsed = ToLyrics(candidate);
        bool translated = parsed.Lines.Count > 0 &&
            parsed.Lines.Count(l => !string.IsNullOrWhiteSpace(l.Translation)) >= Math.Max(1, parsed.Lines.Count / 3);
        return preference switch
        {
            LyricPreference.PreferWordTiming => (parsed.HasWordTiming ? 1.5 : parsed.IsSynced ? 0.3 : 0) + (translated ? 0.4 : 0),
            LyricPreference.PreferTranslation => (parsed.HasWordTiming ? 0.3 : parsed.IsSynced ? 0.15 : 0) + (translated ? 2.0 : 0),
            _ => (parsed.HasWordTiming ? 0.35 : parsed.IsSynced ? 0.2 : 0) + (translated ? 1.1 : 0),
        };
    }

    private static Lyrics ToLyrics(Candidate candidate)
    {
        var lyrics = !string.IsNullOrWhiteSpace(candidate.Yrc)
            ? YrcParser.Parse(candidate.Yrc, candidate.Translation, candidate.Source, candidate.Romaji) : Lyrics.Empty;
        if (lyrics.IsEmpty)
            lyrics = LrcParser.Parse(candidate.Lrc, candidate.Translation, candidate.Source, candidate.Romaji);
        return new Lyrics(lyrics.Lines, lyrics.IsSynced, lyrics.Source,
            new LyricsMatchInfo(candidate.Title, candidate.Artist, candidate.Duration, candidate.Score, candidate.Id));
    }

    public void Refresh(TrackInfo track)
    {
        var path = Path.Combine(_cacheDir, CacheKey(track) + ".json");
        if (File.Exists(path)) File.Delete(path);
        Changed?.Invoke(track);
    }

    public void ClearCache()
    {
        try
        {
            if (Directory.Exists(_cacheDir))
                foreach (var path in Directory.EnumerateFiles(_cacheDir, "*.json", SearchOption.TopDirectoryOnly))
                    File.Delete(path);
            Changed?.Invoke(null);
        }
        catch (Exception ex) { Log.Error("Clearing lyric cache failed", ex); }
    }

    private string LocalPath(TrackInfo track) => Path.Combine(_cacheDir, "local", CacheKey(track) + ".json");
    public bool HasLocalLyrics(TrackInfo track) => File.Exists(LocalPath(track));

    public async Task ImportAsync(TrackInfo track, string path, CancellationToken ct)
    {
        if (new FileInfo(path).Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("歌词文件不能超过2MB");
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".lrc" or ".yrc" or ".txt"))
            throw new InvalidOperationException("请选择LRC、YRC或TXT歌词文件");
        var bytes = await File.ReadAllBytesAsync(path, ct);
        string text;
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding("GB18030").GetString(bytes);
        }
        var entry = new LocalEntry(extension == ".yrc" ? null : text, extension == ".yrc" ? text : null,
            Path.GetFileName(path), track.Title, track.Artist);
        var parsed = extension == ".yrc" ? YrcParser.Parse(text, null, "本地歌词") : LrcParser.Parse(text, null, "本地歌词");
        if (parsed.IsEmpty)
            throw new InvalidOperationException("文件中没有可读取的歌词");
        ct.ThrowIfCancellationRequested();
        WriteJson(LocalPath(track), entry, throwOnFailure: true);
        Changed?.Invoke(track);
    }

    public void RemoveLocalLyrics(TrackInfo track)
    {
        var path = LocalPath(track);
        if (File.Exists(path)) File.Delete(path);
        Changed?.Invoke(track);
    }

    public IReadOnlyList<LocalLyricsSummary> ListLocalLyrics()
    {
        var dir = Path.Combine(_cacheDir, "local");
        if (!Directory.Exists(dir)) return [];
        var list = new List<LocalLyricsSummary>();
        foreach (var path in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var entry = JsonSerializer.Deserialize<LocalEntry>(File.ReadAllText(path));
                if (entry is not null)
                    list.Add(new LocalLyricsSummary(Path.GetFileNameWithoutExtension(path), entry.FileName, entry.Title, entry.Artist));
            }
            catch { }
        }
        return list;
    }

    public void RemoveLocalLyricsByKey(string key)
    {
        var path = Path.Combine(_cacheDir, "local", key + ".json");
        if (File.Exists(path))
        {
            File.Delete(path);
            Changed?.Invoke(null);
        }
    }

    private Lyrics? TryReadLocal(TrackInfo track)
    {
        try
        {
            var path = LocalPath(track);
            if (!File.Exists(path)) return null;
            var entry = JsonSerializer.Deserialize<LocalEntry>(File.ReadAllText(path));
            if (entry is null) return null;
            var lyrics = entry.Yrc is { Length: > 0 } yrc
                ? YrcParser.Parse(yrc, null, "本地歌词") : LrcParser.Parse(entry.Lrc, null, "本地歌词");
            return lyrics.IsEmpty ? null : lyrics;
        }
        catch (Exception ex) { Log.Error("Reading local lyrics failed", ex); return null; }
    }

    private static string CacheKey(TrackInfo track)
    {
        var identity = $"{Normalize(track.Title)}|{Normalize(track.Artist)}|{Normalize(track.Album)}|{Math.Round(track.Duration.TotalSeconds)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
    }

    private static CacheEntry? TryReadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var entry = JsonSerializer.Deserialize<CacheEntry>(File.ReadAllText(path));
            return entry is { Version: CacheVersion } && entry.Source != "none" ? entry : null;
        }
        catch { return null; }
    }

    private static void WriteJson<T>(string path, T entry, bool throwOnFailure = false)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(entry));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Writing lyric cache failed", ex);
            if (throwOnFailure) throw;
        }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
    }
}
