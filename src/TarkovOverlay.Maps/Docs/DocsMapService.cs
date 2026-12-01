using System.Security.Cryptography;
using System.Text;
using SkiaSharp;
using TarkovOverlay.Core;
using TarkovOverlay.Core.Links;
using TarkovOverlay.Maps.Wiki;

namespace TarkovOverlay.Maps.Docs;

public sealed record DocsMapLoad(IReadOnlyList<DocsMapMap>? Maps, string? Note);

/// <summary>
/// 1.6.2: reads the community Tarkov Documents Map's public static data file and its spot screenshots over HTTPS
/// (tarkovdocsmap.com only, never its /api/), keeps them under %LOCALAPPDATA%\TarkovPriceOverlay\docs-cache so they work
/// offline, and re-encodes the WebP screenshots as JPEG so WPF can show them on any Windows install.
/// </summary>
public sealed class DocsMapService
{
    public static readonly TimeSpan DataTtl = TimeSpan.FromDays(3);
    public const int MaxDataBytes = 4_000_000;
    public const int MaxImageBytes = 6_000_000;
    public const int ShownWidth = 720;

    private readonly string _root;
    private readonly IWikiHttp _http;
    private readonly Func<DateTime> _utcNow;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DocsMapLoad? _memo;
    private DateTime _memoAt;

    public DocsMapService(string cacheDir, IWikiHttp http, Func<DateTime>? utcNow = null)
    {
        _root = cacheDir;
        _http = http;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Directory.CreateDirectory(Path.Combine(_root, "shots"));
    }

    private string DataFile => Path.Combine(_root, "map-data.js");

    public static bool IsAllowed(Uri u) => ItemLinks.Safe(u.AbsoluteUri, DocsMapData.Host) != null
        && !u.AbsolutePath.StartsWith("/api", StringComparison.OrdinalIgnoreCase);

    public async Task<DocsMapLoad> GetMapsAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_memo?.Maps != null && _utcNow() - _memoAt < DataTtl) return _memo;
            var fresh = File.Exists(DataFile) && _utcNow() - File.GetLastWriteTimeUtc(DataFile) < DataTtl;
            if (fresh && TryParseFile(out var cached)) return Remember(new DocsMapLoad(cached, null));
            try
            {
                if (!IsAllowed(DocsMapData.DataUri)) return new DocsMapLoad(null, "Blocked an unexpected address.");
                var text = await _http.GetStringAsync(DocsMapData.DataUri, ct).ConfigureAwait(false);
                if (text.Length > MaxDataBytes) throw new FormatException("data file is unexpectedly large");
                var maps = DocsMapData.Parse(text); // throws FormatException/JsonException when the site changed its format
                if (maps.Sum(m => m.Markers.Count) == 0) throw new FormatException("no document spots in the data file");
                AppPaths.AtomicWrite(DataFile, s => { var b = Encoding.UTF8.GetBytes(text); s.Write(b, 0, b.Length); });
                return Remember(new DocsMapLoad(maps, null));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException or TaskCanceledException)
            {
                if (TryParseFile(out var stale)) return Remember(new DocsMapLoad(stale, $"Showing saved screenshots data; couldn't refresh tarkovdocsmap.com ({Short(ex.Message)})."));
                return new DocsMapLoad(null, $"Couldn't load screenshots from tarkovdocsmap.com ({Short(ex.Message)}). Spawn markers still work.");
            }
        }
        finally { _gate.Release(); }
    }

    private DocsMapLoad Remember(DocsMapLoad l) { _memo = l; _memoAt = _utcNow(); return l; }

    private bool TryParseFile(out IReadOnlyList<DocsMapMap>? maps)
    {
        maps = null;
        try
        {
            if (!File.Exists(DataFile)) return false;
            maps = DocsMapData.Parse(File.ReadAllText(DataFile));
            return maps.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException) { maps = null; return false; }
    }

    /// <summary>Local JPEG of the spot's screenshot (downloaded once, then from disk), or null if it isn't available.</summary>
    public async Task<string?> GetScreenshotPathAsync(DocsMapMarker marker, CancellationToken ct = default)
    {
        var uri = DocsMapData.ImageUri(marker.Image);
        if (uri == null || !IsAllowed(uri)) return null;
        var path = ShotPath(uri);
        if (File.Exists(path) && new FileInfo(path).Length > 0) return path;
        try
        {
            var bytes = await _http.GetBytesAsync(uri, ct).ConfigureAwait(false);
            if (bytes.Length == 0 || bytes.Length > MaxImageBytes || !LooksLikeImage(bytes)) return null; // the site answers missing files with its HTML page
            var jpeg = Reencode(bytes, ShownWidth);
            if (jpeg == null) return null;
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllBytesAsync(tmp, jpeg, ct).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
            return path;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            return File.Exists(path) ? path : null;
        }
    }

    public string ShotPath(Uri u) => Path.Combine(_root, "shots", Hash(u.AbsoluteUri) + ".jpg");

    /// <summary>Decodes WebP/PNG/JPEG and writes a JPEG no wider than <paramref name="maxWidth"/>.</summary>
    public static byte[]? Reencode(byte[] bytes, int maxWidth)
    {
        try
        {
            using var src = SKBitmap.Decode(bytes);
            if (src == null || src.Width < 8 || src.Height < 8) return null;
            SKBitmap bmp = src;
            SKBitmap? scaled = null;
            if (src.Width > maxWidth)
            {
                int h = Math.Max(1, (int)Math.Round(src.Height * (double)maxWidth / src.Width));
                scaled = src.Resize(new SKImageInfo(maxWidth, h), SKFilterQuality.High);
                if (scaled != null) bmp = scaled;
            }
            using (scaled)
            {
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
                return data?.ToArray();
            }
        }
        catch (Exception) { return null; }
    }

    internal static bool LooksLikeImage(byte[] b) =>
        b.Length >= 12 && (
            (b[0] == 0xFF && b[1] == 0xD8) ||
            (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) ||
            (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P'));

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..24].ToLowerInvariant();
    private static string Short(string m) => m.Length <= 100 ? m : m[..97] + "…";
}
