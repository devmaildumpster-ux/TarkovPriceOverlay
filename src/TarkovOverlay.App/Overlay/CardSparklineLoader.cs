using TarkovOverlay.App.Services;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Economics;
using TarkovOverlay.Core.Presentation;

namespace TarkovOverlay.App.Overlay;

/// <summary>
/// 1.9.0-beta.1: fills the hover card's 7-day sparkline. The card appears immediately with its reserved line;
/// cached history is drawn at once, otherwise it is fetched in the background and drawn in place only if the
/// same card is still on screen. Requests are deduplicated and cached by <see cref="PriceHistoryCache"/>.
/// </summary>
public sealed class CardSparklineLoader
{
    private readonly CursorCardWindow _card;
    private readonly AppServices _s;
    private readonly PriceHistoryCache _cache;
    private CancellationTokenSource? _waiting;

    public CardSparklineLoader(CursorCardWindow card, AppServices s)
    {
        _card = card; _s = s;
        _cache = new PriceHistoryCache((mode, id, ct) => s.Catalog.GetPriceHistoryAsync(mode, id, ct));
    }

    public bool Enabled => _s.Settings.CardShowSparkline;

    public void Attach()
    {
        _card.WantsSparkline = () => Enabled;
        _card.CardShown += OnCardShown;
    }

    private void OnCardShown(CardModel m, int generation)
    {
        _waiting?.Cancel();
        _waiting = null;
        if (!Enabled || string.IsNullOrEmpty(m.ItemId)) return;
        if (!m.Rows.Any(r => r.Label.StartsWith("Flea", StringComparison.Ordinal) && r.Value != "Unavailable")) return;
        var mode = _s.Catalog.Mode.Id;
        var id = m.ItemId;
        var currency = m.FleaCurrency;
        if (_cache.TryGet(mode, id, out var cached))
        {
            _card.UpdateSparkline(generation, PriceSparkline.Build(cached, DateTimeOffset.UtcNow, currency));
            return;
        }
        if (_s.Catalog.Availability is { IsUp: false }) return; // feed down: don't request, leave the line empty
        var cts = _waiting = new CancellationTokenSource();
        _ = LoadAsync(mode, id, generation, cts, currency);
    }

    private async Task LoadAsync(string mode, string id, int generation, CancellationTokenSource cts, string? currency)
    {
        List<FeedParser.PricePoint>? points;
        try { points = await _cache.GetAsync(mode, id, cts.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Write("sparkline load failed: " + ex.Message); return; }
        if (cts.IsCancellationRequested || !Enabled) return;
        _card.UpdateSparkline(generation, PriceSparkline.Build(points, DateTimeOffset.UtcNow, currency));
    }
}
