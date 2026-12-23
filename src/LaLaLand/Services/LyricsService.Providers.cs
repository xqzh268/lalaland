using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LaLaLand.Models;

namespace LaLaLand.Services;

public sealed partial class LyricsService
{
    private static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ToString() : "";
    private static double Number(JsonElement element, string property) =>
        double.TryParse(Text(element, property), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : 0;
    private static string NestedText(JsonElement element, string property, string child) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? Text(value, child) : "";

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct, Uri? referrer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (referrer is not null)
            request.Headers.Referrer = referrer;
        using var response = await _http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<JsonDocument?> QueryJsonAsync(string url, List<Exception> failures, CancellationToken ct, Uri? referrer = null)
    {
        try { return await GetJsonAsync(url, ct, referrer); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            failures.Add(ex);
            return null;
        }
    }

    private static void ReportUnavailable(List<Exception> failures)
    {
        if (failures.Count > 0) throw new HttpRequestException("歌词来源的部分查询不可用：" + failures[^1].Message, failures[^1],
            (failures[^1] as HttpRequestException)?.StatusCode);
    }

    private async Task<Candidate?> FromNeteaseAsync(TrackInfo track, CancellationToken ct, string? customQuery = null, List<Candidate>? collect = null)
    {
        var seen = new HashSet<string>();
        var failures = new List<Exception>();
        bool manual = !string.IsNullOrWhiteSpace(customQuery);
        var queries = manual
            ? [customQuery!.Trim()]
            : new[] { track.Title + " " + MainArtist(track.Artist), SearchTitle(track.Title) + " " + MainArtist(track.Artist), SearchTitle(track.Title) }.Distinct();
        foreach (var query in queries)
        {
            using var search = await QueryJsonAsync("https://music.163.com/api/search/get/web?s=" + Uri.EscapeDataString(query.Trim()) + "&type=1&offset=0&limit=20", failures, ct);
            if (search is null || !search.RootElement.TryGetProperty("result", out var result) ||
                !result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array) continue;
            var candidates = songs.EnumerateArray().Select(song =>
            {
                var title = Text(song, "name");
                var artist = song.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array
                    ? string.Join(" / ", artists.EnumerateArray().Select(a => Text(a, "name"))) : "";
                var album = NestedText(song, "album", "name");
                var duration = TimeSpan.FromMilliseconds(Math.Max(0, Number(song, "duration")));
                var score = manual ? RelaxedScore(customQuery!, track, title, artist, duration) : Score(track, title, artist, album, duration);
                return new Candidate("网易云音乐", null, null, null, score, title, artist, duration, Text(song, "id"));
            }).Where(c => double.IsFinite(c.Score) && c.Id.Length > 0 && !seen.Contains(c.Id)).OrderByDescending(c => c.Score).Take(3).ToList();
            foreach (var candidate in candidates)
            {
                seen.Add(candidate.Id);
                Candidate? lyrics;
                try { lyrics = await NeteaseLyricsAsync(candidate, ct); }
                catch (Exception ex) when (ex is HttpRequestException or JsonException) { failures.Add(ex); continue; }
                if (lyrics is not null && !ToLyrics(lyrics).IsEmpty)
                {
                    if (collect is null) return lyrics;
                    collect.Add(lyrics);
                }
            }
        }
        if (collect is null || collect.Count == 0) ReportUnavailable(failures);
        return null;
    }

    private async Task<Candidate?> NeteaseLyricsAsync(Candidate candidate, CancellationToken ct)
    {
        Exception? primaryFailure = null;
        try
        {
            const string path = "/api/song/lyric/v1";
            var json = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["id"] = candidate.Id, ["cp"] = "false", ["tv"] = "0", ["lv"] = "0", ["rv"] = "0",
                ["kv"] = "0", ["yv"] = "0", ["ytv"] = "0", ["yrv"] = "0",
            });
            var digest = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes($"nobody{path}use{json}md5forencrypt"))).ToLowerInvariant();
            using var aes = Aes.Create();
            aes.Key = Encoding.UTF8.GetBytes("e82ckenh8dichen8");
            var encrypted = aes.EncryptEcb(Encoding.UTF8.GetBytes($"{path}-36cd479b6b5-{json}-36cd479b6b5-{digest}"), PaddingMode.PKCS7);
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://interface3.music.163.com/eapi/song/lyric/v1");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["params"] = Convert.ToHexString(encrypted) });
            request.Headers.Referrer = new Uri("https://music.163.com/");
            request.Headers.TryAddWithoutValidation("Cookie", "os=pc; appver=3.0.0");
            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var lyrics = WithNeteaseLyrics(candidate, document.RootElement);
            if (!ToLyrics(lyrics).IsEmpty) return lyrics;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { primaryFailure = ex; Log.Error("Netease word lyrics unavailable, trying LRC", ex); }
        using var fallback = await GetJsonAsync($"https://music.163.com/api/song/lyric?id={Uri.EscapeDataString(candidate.Id)}&lv=1&tv=-1&rv=-1", ct);
        var plain = fallback is null ? null : WithNeteaseLyrics(candidate, fallback.RootElement);
        // An empty fallback doesn't prove there are no lyrics when the primary endpoint never answered.
        if (primaryFailure is not null && (plain is null || ToLyrics(plain).IsEmpty))
            throw new HttpRequestException("网易云歌词接口不可用", primaryFailure, (primaryFailure as HttpRequestException)?.StatusCode);
        return plain;
    }

    private static Candidate WithNeteaseLyrics(Candidate candidate, JsonElement root)
    {
        var roma = NestedText(root, "romalrc", "lyric");
        if (string.IsNullOrWhiteSpace(roma)) roma = NestedText(root, "yromalrc", "lyric");
        return candidate with
        {
            Lrc = NestedText(root, "lrc", "lyric"),
            Translation = NestedText(root, "tlyric", "lyric"),
            Yrc = NestedText(root, "yrc", "lyric"),
            Romaji = string.IsNullOrWhiteSpace(roma) ? null : roma,
        };
    }

    private async Task<Candidate?> FromLrclibAsync(TrackInfo track, CancellationToken ct, string? customQuery = null, List<Candidate>? collect = null)
    {
        string Parameters(string title, string artist) => "track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(artist);
        Candidate? plainFallback = null;
        var failures = new List<Exception>();
        bool manual = !string.IsNullOrWhiteSpace(customQuery);
        if (!manual)
        {
            using var exact = await QueryJsonAsync("https://lrclib.net/api/get?" + Parameters(track.Title, track.Artist) +
                "&album_name=" + Uri.EscapeDataString(track.Album) + "&duration=" + track.Duration.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture), failures, ct);
            if (exact is not null && LrclibCandidate(track, exact.RootElement, null) is { } found && !ToLyrics(found).IsEmpty)
            {
                if (collect is not null) collect.Add(found);
                else if (ToLyrics(found).IsSynced) return found;
                else plainFallback = found;
            }
        }
        var queries = manual
            ? ["q=" + Uri.EscapeDataString(customQuery!.Trim())]
            : new[] { Parameters(track.Title, MainArtist(track.Artist)), Parameters(SearchTitle(track.Title), MainArtist(track.Artist)),
                "q=" + Uri.EscapeDataString(SearchTitle(track.Title) + " " + MainArtist(track.Artist)),
                "q=" + Uri.EscapeDataString(SearchTitle(track.Title)) }.Distinct();
        foreach (var query in queries)
        {
            JsonDocument? searchResult;
            try { searchResult = await QueryJsonAsync("https://lrclib.net/api/search?" + query, failures, ct); }
            catch (Exception) when (plainFallback is not null && collect is null) { return plainFallback; }
            using var search = searchResult;
            if (search is null || search.RootElement.ValueKind != JsonValueKind.Array) continue;
            var scored = search.RootElement.EnumerateArray()
                .Select(song => LrclibCandidate(track, song, customQuery))
                .Where(c => c is not null)
                .Select(c => c!)
                .Where(c => !ToLyrics(c).IsEmpty)
                .OrderByDescending(c => c.Score + Quality(c, Options.Preference))
                .ToList();
            if (collect is not null)
            {
                foreach (var item in scored.Take(3))
                    if (collect.All(e => e.Source != item.Source || e.Id != item.Id))
                        collect.Add(item);
                continue;
            }
            var best = scored.FirstOrDefault();
            if (best is not null)
            {
                if (ToLyrics(best).IsSynced) return best;
                if (plainFallback is null || best.Score > plainFallback.Score) plainFallback = best;
            }
        }
        if (collect is null && plainFallback is null) ReportUnavailable(failures);
        return plainFallback;
    }

    private static Candidate? LrclibCandidate(TrackInfo track, JsonElement song, string? customQuery)
    {
        var title = Text(song, "trackName");
        var artist = Text(song, "artistName");
        var duration = TimeSpan.FromSeconds(Math.Max(0, Number(song, "duration")));
        var score = !string.IsNullOrWhiteSpace(customQuery)
            ? RelaxedScore(customQuery, track, title, artist, duration)
            : Score(track, title, artist, Text(song, "albumName"), duration);
        if (!double.IsFinite(score)) return null;
        var synced = Text(song, "syncedLyrics");
        return new Candidate("LRCLIB", string.IsNullOrWhiteSpace(synced) ? Text(song, "plainLyrics") : synced,
            null, null, score, title, artist, duration, Text(song, "id"));
    }

    private async Task<Candidate?> FromKugouAsync(TrackInfo track, CancellationToken ct, string? customQuery = null, List<Candidate>? collect = null)
    {
        var seen = new HashSet<string>();
        var failures = new List<Exception>();
        bool manual = !string.IsNullOrWhiteSpace(customQuery);
        var queries = manual
            ? [customQuery!.Trim()]
            : new[] { track.Title + " " + MainArtist(track.Artist), SearchTitle(track.Title) + " " + MainArtist(track.Artist), SearchTitle(track.Title) }.Distinct();
        foreach (var query in queries)
        {
            using var search = await QueryJsonAsync("https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword=" +
                Uri.EscapeDataString(query.Trim()) + "&duration=" + Math.Round(track.Duration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture), failures, ct);
            if (search is null || !search.RootElement.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array) continue;
            var matches = candidates.EnumerateArray().Select(song =>
            {
                var title = Text(song, "song");
                var artist = Text(song, "singer");
                var duration = TimeSpan.FromMilliseconds(Math.Max(0, Number(song, "duration")));
                var score = manual ? RelaxedScore(customQuery!, track, title, artist, duration) : Score(track, title, artist, "", duration);
                return (Candidate: new Candidate("酷狗音乐", null, null, null, score, title, artist, duration, Text(song, "id")),
                    AccessKey: Text(song, "accesskey"));
            }).Where(c => double.IsFinite(c.Candidate.Score) && c.Candidate.Id.Length > 0 && !seen.Contains(c.Candidate.Id))
                .OrderByDescending(c => c.Candidate.Score).Take(3).ToList();
            foreach (var match in matches)
            {
                seen.Add(match.Candidate.Id);
                using var download = await QueryJsonAsync("https://lyrics.kugou.com/download?ver=1&client=pc&id=" + Uri.EscapeDataString(match.Candidate.Id) +
                    "&accesskey=" + Uri.EscapeDataString(match.AccessKey) + "&fmt=lrc&charset=utf8", failures, ct);
                if (download is null) continue;
                var content = Text(download.RootElement, "content");
                if (content.Length == 0) continue;
                try
                {
                    var candidate = match.Candidate with { Lrc = Encoding.UTF8.GetString(Convert.FromBase64String(content)) };
                    if (!ToLyrics(candidate).IsEmpty)
                    {
                        if (collect is null) return candidate;
                        collect.Add(candidate);
                    }
                }
                catch (FormatException) { /* Malformed candidate; another matching recording may work. */ }
            }
        }
        if (collect is null || collect.Count == 0) ReportUnavailable(failures);
        return null;
    }

    private static readonly Uri QqMusicReferrer = new("https://y.qq.com/portal/player.html");

    /// <summary>
    /// QQ音乐的搜索接口返回 songmid，歌词接口要求带 y.qq.com Referer。
    /// 这里仅读取公开的歌词元数据，不需要 QQ 登录态或播放接口凭据。
    /// </summary>
    private async Task<Candidate?> FromQqMusicAsync(TrackInfo track, CancellationToken ct, string? customQuery = null, List<Candidate>? collect = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var failures = new List<Exception>();
        bool manual = !string.IsNullOrWhiteSpace(customQuery);
        var queries = manual
            ? [customQuery!.Trim()]
            : new[]
            {
                track.Title + " " + MainArtist(track.Artist),
                SearchTitle(track.Title) + " " + MainArtist(track.Artist),
                SearchTitle(track.Title),
            }.Distinct(StringComparer.Ordinal);

        foreach (var query in queries)
        {
            var url = "https://c.y.qq.com/soso/fcgi-bin/client_search_cp?new_json=1&format=json&w=" +
                Uri.EscapeDataString(query.Trim()) + "&p=1&n=20";
            using var search = await QueryJsonAsync(url, failures, ct, QqMusicReferrer);
            if (search is null || !search.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("song", out var song) ||
                !song.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array)
                continue;

            var candidates = list.EnumerateArray().Select(item =>
            {
                var title = Text(item, "name");
                var artist = item.TryGetProperty("singer", out var singers) && singers.ValueKind == JsonValueKind.Array
                    ? string.Join(" / ", singers.EnumerateArray().Select(s => Text(s, "name"))) : "";
                var album = NestedText(item, "album", "name");
                var duration = TimeSpan.FromSeconds(Math.Max(0, Number(item, "interval")));
                var id = Text(item, "mid");
                if (id.Length == 0) id = Text(item, "songmid");
                var score = manual ? RelaxedScore(customQuery!, track, title, artist, duration) : Score(track, title, artist, album, duration);
                return new Candidate("QQ音乐", null, null, null, score, title, artist, duration, id);
            }).Where(c => double.IsFinite(c.Score) && c.Id.Length > 0 && seen.Add(c.Id))
                .OrderByDescending(c => c.Score).Take(3).ToList();

            foreach (var candidate in candidates)
            {
                var lyrics = await QqMusicLyricsAsync(candidate, ct, failures);
                if (lyrics is not null && !ToLyrics(lyrics).IsEmpty)
                {
                    if (collect is null) return lyrics;
                    collect.Add(lyrics);
                }
            }
        }

        if (collect is null || collect.Count == 0) ReportUnavailable(failures);
        return null;
    }

    private async Task<Candidate?> QqMusicLyricsAsync(Candidate candidate, CancellationToken ct, List<Exception> failures)
    {
        var url = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid=" +
            Uri.EscapeDataString(candidate.Id) + "&format=json&nobase64=1&inCharset=utf8&outCharset=utf-8";
        using var document = await QueryJsonAsync(url, failures, ct, QqMusicReferrer);
        if (document is null) return null;
        var root = document.RootElement;
        if (Number(root, "retcode") != 0 || Number(root, "code") != 0)
            return null;

        var lrc = DecodeQqField(Text(root, "lyric"));
        var translation = DecodeQqField(Text(root, "trans"));
        if (string.IsNullOrWhiteSpace(lrc)) return null;
        if (LrcParser.Parse(lrc, translation, "QQ音乐").IsEmpty) return null;
        return candidate with { Lrc = lrc, Translation = translation };
    }

    private static string DecodeQqField(string value)
    {
        if (value.Contains('[', StringComparison.Ordinal)) return value;
        var decoded = TryDecodeBase64(value);
        return decoded?.Contains('[', StringComparison.Ordinal) == true ? decoded : value;
    }

    private static string? TryDecodeBase64(string value)
    {
        try
        {
            var bytes = Convert.FromBase64String(value.Trim());
            return Encoding.UTF8.GetString(bytes);
        }
        catch (FormatException) { return null; }
    }
}
