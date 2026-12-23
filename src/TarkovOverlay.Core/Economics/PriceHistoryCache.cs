using TarkovOverlay.Core.Catalog;

namespace TarkovOverlay.Core.Economics;

/// <summary>
/// 1.9.0-beta.1: in-memory TTL cache around the 7-day price history fetch, keyed by (mode, item id).
/// Concurrent requests for the same key share one fetch (in-flight dedupe). A caller that gives up
/// (mouse moved away) only stops waiting; the shared fetch still completes and fills the cache.
/// Failures are cached briefly so a broken feed is not hammered by repeated hovers.
/// </summary>
public sealed class PriceHistoryCache
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(25);
    public static readonly TimeSpan FailureTtl = TimeSpan.FromMinutes(2);

    private readonly Func<string, string, CancellationToken, Task<List<FeedParser.PricePoint>?>> _fetch;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _ttl;
    private readonly object _sync = new();
    private readonly Dictionary<(string Mode, string Id), (DateTimeOffset At, List<FeedParser.PricePoint>? Points)> _cache = new();
    private readonly Dictionary<(string Mode, string Id), Task<List<FeedParser.PricePoint>?>> _inflight = new();

    public PriceHistoryCache(Func<string, string, CancellationToken, Task<List<FeedParser.PricePoint>?>> fetch, Func<DateTimeOffset>? now = null, TimeSpan? ttl = null)
    {
        _fetch = fetch; _now = now ?? (() => DateTimeOffset.UtcNow); _ttl = ttl ?? DefaultTtl;
    }

    /// <summary>Requests started (network fetches), for tests/diagnostics.</summary>
    public int FetchCount => Volatile.Read(ref _fetches);
    private int _fetches;

    /// <summary>Cached points if fresh; false when absent or expired. Never starts a fetch.</summary>
    public bool TryGet(string mode, string itemId, out List<FeedParser.PricePoint>? points)
    {
        lock (_sync)
        {
            if (_cache.TryGetValue((mode, itemId), out var e) && Fresh(e)) { points = e.Points; return true; }
        }
        points = null;
        return false;
    }

    private bool Fresh((DateTimeOffset At, List<FeedParser.PricePoint>? Points) e) =>
        _now() - e.At < (e.Points == null ? Min(_ttl, FailureTtl) : _ttl);

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>Returns cached history or fetches it (shared with any identical in-flight request).</summary>
    public async Task<List<FeedParser.PricePoint>?> GetAsync(string mode, string itemId, CancellationToken ct = default)
    {
        Task<List<FeedParser.PricePoint>?> task;
        var key = (mode, itemId);
        lock (_sync)
        {
            if (_cache.TryGetValue(key, out var e) && Fresh(e)) return e.Points;
            if (!_inflight.TryGetValue(key, out task!))
            {
                task = FetchAsync(key);
                _inflight[key] = task;
            }
        }
        if (!ct.CanBeCanceled) return await task.ConfigureAwait(false);
        var cancel = new TaskCompletionSource<List<FeedParser.PricePoint>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => cancel.TrySetCanceled(ct));
        var done = await Task.WhenAny(task, cancel.Task).ConfigureAwait(false);
        return await done.ConfigureAwait(false);
    }

    private async Task<List<FeedParser.PricePoint>?> FetchAsync((string Mode, string Id) key)
    {
        await Task.Yield();
        Interlocked.Increment(ref _fetches);
        List<FeedParser.PricePoint>? result = null;
        try { result = await _fetch(key.Mode, key.Id, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { result = null; }
        lock (_sync)
        {
            _cache[key] = (_now(), result);
            _inflight.Remove(key);
            if (_cache.Count > 500)
                foreach (var k in _cache.Where(kv => !Fresh(kv.Value)).Select(kv => kv.Key).ToList()) _cache.Remove(k);
        }
        return result;
    }
}
