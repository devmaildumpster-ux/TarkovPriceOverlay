namespace TarkovOverlay.Core.Catalog;

/// <summary>Flea market currencies and single-currency price history.</summary>
public static class FleaCurrency
{
    /// <summary>First euro prices on the Seasonal PvP flea market (patch 1.4.0.0).</summary>
    public static readonly DateTimeOffset SeasonalEuroStart = new(2026, 12, 26, 22, 0, 0, TimeSpan.Zero);

    public static double? Rate(IReadOnlyDictionary<string, CatalogItem> items, string currency)
    {
        if (currency == "RUB") return 1;
        string? id = currency switch { "EUR" => KnownIds.Euros, "USD" => KnownIds.Dollars, _ => null };
        if (id != null && items.TryGetValue(id, out var money) && money.BasePrice is > 0) return money.BasePrice.Value;
        var ratios = items.Values
            .SelectMany(i => i.SellToTrader.Select(s => (s.Currency, s.Price, s.PriceRub))
                .Concat(i.BuyFromTrader.Select(b => (b.Currency, b.Price, b.PriceRub))))
            .Where(o => o.Currency == currency && o.Price >= 10 && o.PriceRub > 0)
            .Select(o => (double)o.PriceRub / o.Price)
            .OrderBy(v => v).ToList();
        return ratios.Count == 0 ? null : ratios[ratios.Count / 2];
    }

    /// <summary>
    /// The latest uninterrupted run of history points in one currency. Points without a currency are legacy rouble points.
    /// When <paramref name="currency"/> is given and the latest run uses another currency, nothing is returned.
    /// </summary>
    public static List<FeedParser.PricePoint> Consistent(IEnumerable<FeedParser.PricePoint>? points, string? currency = null)
    {
        if (points == null) return new();
        var sorted = points.OrderBy(p => p.Time).ToList();
        if (sorted.Count == 0) return sorted;
        static string Cur(FeedParser.PricePoint p) => string.IsNullOrWhiteSpace(p.Currency) ? "RUB" : p.Currency.ToUpperInvariant();
        string last = Cur(sorted[^1]);
        if (currency != null && !string.Equals(last, currency, StringComparison.OrdinalIgnoreCase)) return new();
        int start = sorted.Count - 1;
        while (start > 0 && Cur(sorted[start - 1]) == last) start--;
        return sorted.GetRange(start, sorted.Count - start);
    }

    /// <summary>
    /// The feed's 48h change for euro flea prices can compare against rouble prices until three days after the switch
    /// (a 24h average compared with the one about 48h earlier). Hide it during that period.
    /// </summary>
    public static double? Change48h(CatalogItem item, DateTimeOffset now)
    {
        if (item.FleaCurrency == "EUR")
        {
            var until = SeasonalEuroStart.AddDays(3);
            if (now < until || (item.LastScan is { } scan && scan < until)) return null;
        }
        return item.ChangeLast48hPercent;
    }

    /// <summary>Seasonal catalogs cached by older versions after the switch to euros carry no currency.</summary>
    public static void MigrateLegacyCache(CatalogSnapshot snap)
    {
        if (snap.ModeId != "pvp-season" || snap.Market == null || snap.Market.Currency != null) return;
        if (snap.FetchedAt < SeasonalEuroStart) return;
        var rate = Rate(snap.Items, "EUR");
        snap.Market = snap.Market with { Currency = "EUR" };
        foreach (var it in snap.Items.Values)
        {
            it.FleaCurrencyCode = "EUR";
            it.FleaRubRate = rate;
        }
    }
}
