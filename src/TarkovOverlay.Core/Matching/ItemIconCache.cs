using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Detection;

namespace TarkovOverlay.Core.Matching;

/// <summary>Looks up a catalog item's tarkov.dev icon, or null when offline / missing / undecodable.</summary>
public interface IItemIconSource
{
    Task<RgbImage?> GetAsync(CatalogItem item, CancellationToken ct = default);
}

/// <summary>
/// 1.6.1: lazily fetches tarkov.dev <c>iconLink</c> / <c>gridImageLink</c> for candidate items only
/// (never a bulk download at startup) and caches the original bytes under
/// %LOCALAPPDATA%\TarkovPriceOverlay\icon-cache\. Network or decode failures return null so the
/// matcher can fall back to cell-size scoring alone.
/// </summary>
public sealed class ItemIconCache : IItemIconSource, IDisposable
{
    public const string UserAgent = "TarkovPriceOverlay/1.6.1 (icon-cache; +https://github.com/devmaildumpster-ux/TarkovPriceOverlay)";

    private readonly string _dir;
    private readonly HttpClient? _http;
    private readonly bool _ownsHttp;
    private readonly Dictionary<string, RgbImage?> _mem = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<RgbImage?>> _inflight = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public string CacheDir => _dir;

    public ItemIconCache(string cacheDir, HttpClient? http = null, TimeSpan? timeout = null)
    {
        _dir = cacheDir;
        Directory.CreateDirectory(_dir);
        PatchCache.RetireFiles(_dir, Path.Combine(_dir, "icons-" + PatchCache.Id + ".txt"), "*.img", "*.ppm");
        if (http != null)
        {
            _http = http;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(5) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            _ownsHttp = true;
        }
    }

    /// <summary>Tests: pre-load an icon so no HTTP is needed.</summary>
    public void Seed(string itemId, RgbImage image, byte[]? originalBytes = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(itemId);
        lock (_gate) _mem[itemId] = image;
        if (originalBytes is { Length: > 0 })
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllBytes(PathFor(itemId), originalBytes);
        }
        else
        {
            Directory.CreateDirectory(_dir);
            using var fs = File.Create(PpmPathFor(itemId));
            Ppm.Write(image, fs);
        }
    }

    /// <summary>Tests: a source that never talks to the network (GetAsync returns null unless seeded / on disk).</summary>
    public void DisableNetwork()
    {
        // A null _http cannot be assigned after construction; we just skip fetch in GetAsync via a flag.
        _network = false;
    }
    private bool _network = true;

    public async Task<RgbImage?> GetAsync(CatalogItem item, CancellationToken ct = default)
    {
        if (item is null || string.IsNullOrEmpty(item.Id)) return null;
        Task<RgbImage?> task;
        lock (_gate)
        {
            if (_mem.TryGetValue(item.Id, out var hit)) return hit;
            if (!_inflight.TryGetValue(item.Id, out task!))
            {
                task = LoadAsync(item, ct);
                _inflight[item.Id] = task;
            }
        }
        try
        {
            var img = await task.ConfigureAwait(false);
            lock (_gate) _mem[item.Id] = img;
            return img;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            lock (_gate)
            {
                if (_inflight.TryGetValue(item.Id, out var inflight) && ReferenceEquals(inflight, task))
                    _inflight.Remove(item.Id);
            }
        }
    }

    private async Task<RgbImage?> LoadAsync(CatalogItem item, CancellationToken ct)
    {
        // Disk first (PNG/WebP bytes or a PPM seed) so we stay offline after the first success.
        var bin = PathFor(item.Id);
        RgbImage? outdated = null;
        if (File.Exists(bin))
        {
            try
            {
                bool old = PatchCache.IsRetired(bin);
                var bytes = await File.ReadAllBytesAsync(bin, ct).ConfigureAwait(false);
                var decoded = IconImageCodec.TryDecode(bytes);
                if (decoded != null)
                {
                    if (!old) return decoded;
                    outdated = decoded;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            { /* fall through to PPM / network */ }
        }
        var ppm = PpmPathFor(item.Id);
        if (File.Exists(ppm))
        {
            try
            {
                bool old = PatchCache.IsRetired(ppm);
                await using var fs = File.OpenRead(ppm);
                var seeded = Ppm.Read(fs);
                if (!old) return seeded;
                outdated ??= seeded;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            { /* fall through */ }
        }

        if (!_network || _http == null) return outdated;
        foreach (var url in Urls(item))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                var decoded = IconImageCodec.TryDecode(bytes);
                if (decoded == null) continue;
                try
                {
                    Directory.CreateDirectory(_dir);
                    var tmp = bin + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
                    File.Move(tmp, bin, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { /* in-memory still works this session */ }
                return decoded;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                continue;
            }
        }
        return outdated;
    }

    private static IEnumerable<string> Urls(CatalogItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.IconLink)) yield return item.IconLink!;
        if (!string.IsNullOrWhiteSpace(item.GridImageLink) &&
            !string.Equals(item.GridImageLink, item.IconLink, StringComparison.OrdinalIgnoreCase))
            yield return item.GridImageLink!;
    }

    private string PathFor(string id) => Path.Combine(_dir, Sanitize(id) + ".img");
    private string PpmPathFor(string id) => Path.Combine(_dir, Sanitize(id) + ".ppm");

    private static string Sanitize(string id)
    {
        var chars = id.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        var s = new string(chars);
        return s.Length == 0 ? "item" : s.Length <= 80 ? s : s[..80];
    }

    public void Dispose()
    {
        if (_ownsHttp) _http?.Dispose();
    }
}
