using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TarkovOverlay.Core;
using TarkovOverlay.Core.Links;

namespace TarkovOverlay.Maps.Wiki;

public interface IWikiHttp
{
    Task<string> GetStringAsync(Uri url, CancellationToken ct);
    Task<byte[]> GetBytesAsync(Uri url, CancellationToken ct);
}

public sealed class WikiHttpClient : IWikiHttp
{
    private readonly HttpClient _http;
    public WikiHttpClient(HttpClient http) => _http = http;
    public Task<string> GetStringAsync(Uri url, CancellationToken ct) => _http.GetStringAsync(url, ct);
    public async Task<byte[]> GetBytesAsync(Uri url, CancellationToken ct) => await _http.GetByteArrayAsync(url, ct);
}

/// <summary>
/// Fetches Tarkov Wiki page images over HTTPS, keeps thumbnails under %LOCALAPPDATA%\TarkovPriceOverlay\wiki-cache,
/// and never talks to a host other than the wiki or its image CDN.
/// </summary>
public sealed class WikiImageService
{
    public const string CdnHost = "static.wikia.nocookie.net";
    public static readonly TimeSpan PageTtl = TimeSpan.FromDays(7);
    public const int MaxThumbBytes = 2_000_000;

    private readonly string _root;
    private readonly IWikiHttp _http;
    private readonly object _gate = new();

    public WikiImageService(string cacheDir, IWikiHttp http)
    {
        _root = cacheDir;
        _http = http;
        Directory.CreateDirectory(Path.Combine(_root, "pages"));
        Directory.CreateDirectory(Path.Combine(_root, "thumbs"));
    }

    public static bool IsAllowed(Uri url) =>
        ItemLinks.Safe(url.AbsoluteUri, ItemLinks.WikiHost) != null
        || ItemLinks.Safe(url.AbsoluteUri, CdnHost) != null;

    public async Task<WikiPageImages> GetPageImagesAsync(string? wikiLink, CancellationToken ct = default)
    {
        if (!WikiPage.TryParse(wikiLink, out var title, out var pageUrl))
            return new WikiPageImages("", wikiLink ?? "", Array.Empty<WikiImage>(), "No Tarkov Wiki page is linked for this quest.");

        var cacheFile = Path.Combine(_root, "pages", SafeFile(title) + ".json");
        if (TryReadCache(cacheFile, out var cached) && cached != null) return cached;

        try
        {
            var query = WikiPage.QueryUri(title);
            if (!IsAllowed(query)) return new WikiPageImages(title, pageUrl.AbsoluteUri, Array.Empty<WikiImage>(), "Blocked an unexpected wiki address.");
            var json = await _http.GetStringAsync(query, ct);
            var images = ParseMediaWiki(json, title);
            var selected = WikiImageFilter.Select(images);
            var page = new WikiPageImages(title, pageUrl.AbsoluteUri, selected,
                selected.Count == 0 ? "The wiki page has no location pictures we can show (or only icons / trader portraits)." : null);
            WriteCache(cacheFile, page);
            return page;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            if (TryReadCache(cacheFile, out var stale, ignoreAge: true) && stale != null && stale.Images.Count > 0)
                return stale with { Note = "Showing a saved copy; couldn't refresh the wiki (" + Short(ex.Message) + ")." };
            return new WikiPageImages(title, pageUrl.AbsoluteUri, Array.Empty<WikiImage>(),
                "Couldn't load pictures from the Tarkov Wiki (" + Short(ex.Message) + "). The quest text still works offline.");
        }
    }

    public async Task<string?> GetThumbnailPathAsync(WikiImage img, CancellationToken ct = default)
    {
        var src = img.ThumbUrl ?? img.Url;
        if (string.IsNullOrWhiteSpace(src) || !Uri.TryCreate(src, UriKind.Absolute, out var u) || !IsAllowed(u)) return null;
        var path = Path.Combine(_root, "thumbs", Hash(src) + Ext(u, img.Mime));
        if (File.Exists(path) && new FileInfo(path).Length > 0) return path;
        try
        {
            var bytes = await _http.GetBytesAsync(u, ct);
            if (bytes.Length == 0 || bytes.Length > MaxThumbBytes) return null;
            if (!LooksLikeImage(bytes)) return null;
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            return path;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>Reads generator=images MediaWiki JSON into <see cref="WikiImage"/> records (unfiltered).</summary>
    public static List<WikiImage> ParseMediaWiki(string json, string fallbackTitle)
    {
        var list = new List<WikiImage>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.Object) return list;
        if (!query.TryGetProperty("pages", out var pages)) return list;
        foreach (var page in Pages(pages))
        {
            if (!page.TryGetProperty("imageinfo", out var info) || info.ValueKind != JsonValueKind.Array) continue;
            var ii = info.EnumerateArray().FirstOrDefault();
            if (ii.ValueKind != JsonValueKind.Object) continue;
            var url = Str(ii, "url");
            if (string.IsNullOrWhiteSpace(url)) continue;
            var title = Str(page, "title") ?? fallbackTitle;
            var file = title.StartsWith("File:", StringComparison.OrdinalIgnoreCase) ? title[5..] : title;
            var thumb = Str(ii, "thumburl");
            int w = Int(ii, "width"), h = Int(ii, "height");
            var mime = Str(ii, "mime");
            var caption = Caption(ii);
            list.Add(new WikiImage(title, file, url, thumb, w, h, mime, caption));
        }
        return list;
    }

    private static IEnumerable<JsonElement> Pages(JsonElement pages) => pages.ValueKind switch
    {
        JsonValueKind.Array => pages.EnumerateArray(),
        JsonValueKind.Object => pages.EnumerateObject().Select(p => p.Value),
        _ => Enumerable.Empty<JsonElement>(),
    };

    private static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int Int(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    private static string? Caption(JsonElement ii)
    {
        if (!ii.TryGetProperty("extmetadata", out var meta) || meta.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in new[] { "ImageDescription", "ObjectName", "Categories" })
        {
            if (!meta.TryGetProperty(key, out var p) || p.ValueKind != JsonValueKind.Object) continue;
            var v = Str(p, "value");
            if (string.IsNullOrWhiteSpace(v)) continue;
            var plain = System.Text.RegularExpressions.Regex.Replace(v, "<[^>]+>", " ");
            plain = System.Net.WebUtility.HtmlDecode(plain);
            plain = System.Text.RegularExpressions.Regex.Replace(plain, @"\s+", " ").Trim();
            if (plain.Length > 160) plain = plain[..157] + "…";
            if (plain.Length > 0 && key != "Categories") return plain;
        }
        return null;
    }

    private bool TryReadCache(string file, out WikiPageImages? page, bool ignoreAge = false)
    {
        page = null;
        try
        {
            if (!File.Exists(file)) return false;
            if (!ignoreAge && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > PageTtl) return false;
            var wrap = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(file));
            if (wrap?.Page == null) return false;
            page = wrap.Page;
            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }

    private void WriteCache(string file, WikiPageImages page)
    {
        try
        {
            lock (_gate)
            {
                AppPaths.AtomicWrite(file, s =>
                {
                    using var w = new Utf8JsonWriter(s, new JsonWriterOptions { Indented = true });
                    JsonSerializer.Serialize(w, new CacheFile { FetchedAt = DateTimeOffset.UtcNow, Page = page });
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class CacheFile
    {
        public DateTimeOffset FetchedAt { get; set; }
        public WikiPageImages? Page { get; set; }
    }

    private static string SafeFile(string title)
    {
        var t = string.Concat(title.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        if (t.Length > 80) t = t[..80];
        return t.Length == 0 ? "_" : t;
    }

    private static string Hash(string s)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(bytes)[..24].ToLowerInvariant();
    }

    private static string Ext(Uri u, string? mime)
    {
        var path = u.AbsolutePath.ToLowerInvariant();
        if (path.EndsWith(".png")) return ".png";
        if (path.EndsWith(".webp")) return ".webp";
        if (path.EndsWith(".gif")) return ".gif";
        if (path.EndsWith(".jpg") || path.EndsWith(".jpeg")) return ".jpg";
        return mime switch
        {
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            _ => ".jpg",
        };
    }

    private static bool LooksLikeImage(byte[] b) =>
        b.Length >= 8 && (
            (b[0] == 0xFF && b[1] == 0xD8) || // jpeg
            (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) || // png
            (b[0] == 'G' && b[1] == 'I' && b[2] == 'F') ||
            (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F')); // webp in RIFF

    private static string Short(string m) => m.Length <= 120 ? m : m[..117] + "…";
}
