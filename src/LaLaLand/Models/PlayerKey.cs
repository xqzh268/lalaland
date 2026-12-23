namespace LaLaLand.Models;

/// <summary>
/// Stable per-player key for remembered settings. Store and desktop editions of one player share a key; other apps use
/// their package or executable name. A full local path never becomes part of a key.
/// </summary>
public static class PlayerKey
{
    private const int MaxLength = 128;

    public static string? From(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return null;

        // Reduce to the identifier before looking for vendor tokens, so folder names in a path cannot match.
        string name = appId.Trim().TrimEnd('\\', '/');
        int separator = name.LastIndexOfAny(['\\', '/']);
        if (separator >= 0)
            name = name[(separator + 1)..];
        else if (name.IndexOf('!') is var bang and >= 0)
            name = name[..bang].Split('_')[0]; // "PackageName_publisherHash!App"
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        name = name.Trim().ToLowerInvariant();
        if (name.Length == 0)
            return null;

        if (Has("applemusic") || Has("apple.music")) return "applemusic";
        if (Has("spotify")) return "spotify";
        if (Has("netease") || Has("cloudmusic") || Has("163music") || Has("music.163")) return "netease";
        // Kugou before QQ Music: both belong to Tencent Music.
        if (Has("kugou") || Has("kgmusic") || Has("酷狗")) return "kugou";
        if (Has("qqmusic") || Has("qq.music") || Has("tencentmusic")) return "qqmusic";
        return name.Length > MaxLength ? name[..MaxLength] : name;

        bool Has(string token) => name.Contains(token, StringComparison.Ordinal);
    }

    /// <summary>Whether a persisted / imported key is acceptable (in particular: not a path).</summary>
    public static bool IsValid(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= MaxLength && key.IndexOfAny(['\\', '/']) < 0;
}
