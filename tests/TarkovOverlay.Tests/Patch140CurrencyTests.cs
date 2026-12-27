using System.Net;
using System.Text.Json;
using TarkovOverlay.Core;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Detection;
using TarkovOverlay.Core.Economics;
using TarkovOverlay.Core.Matching;
using TarkovOverlay.Core.Presentation;
using Xunit;

namespace TarkovOverlay.Tests;

public class Patch140CurrencyTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);

    private static FeedParser.ItemsResult Parse(string? currencies, bool euroItem = true, long price = 200)
    {
        var items = new Dictionary<string, object>
        {
            ["item1"] = new
            {
                id = "item1", name = "Test item", width = 1, height = 1, basePrice = 15000, avg24hPrice = price,
                lastLowPrice = 190, low24hPrice = 180, high24hPrice = 220, lastOfferCount = 3, changeLast48hPercent = 12,
                lastScan = Now.ToString("O"),
                sellToTrader = new[] { new { trader = "t1", price = 12000, priceRUB = 12000, currency = "RUB" } },
            },
        };
        if (euroItem) items[KnownIds.Euros] = new { id = KnownIds.Euros, name = "Euros", basePrice = 100 };
        var market = new Dictionary<string, object> { ["enabled"] = true, ["sellOfferFeeRate"] = 0.1, ["sellRequirementFeeRate"] = 0.1 };
        if (currencies != null) market["allowedCurrencies"] = JsonSerializer.Deserialize<string[]>(currencies)!;
        var json = JsonSerializer.Serialize(new { data = new { items, fleaMarket = market } });
        using var doc = JsonDocument.Parse(json);
        return FeedParser.ParseItems(doc, null);
    }

    [Fact]
    public void Seasonal_euro_prices_are_shown_in_euros_and_compared_in_roubles()
    {
        var parsed = Parse("[\"EUR\"]");
        var item = parsed.Items["item1"];
        Assert.Equal("EUR", parsed.Market!.Currency);
        Assert.Equal("EUR", item.FleaCurrency);
        Assert.Equal(200, item.Avg24hPrice);
        Assert.Equal(20000, item.FleaToRub(item.Avg24hPrice));

        var summary = new PriceCalculator(parsed.Market, () => Now).Summarize(item);
        Assert.Equal(SaleRoute.FleaNet, summary.PerSlot!.Route);
        Assert.InRange(summary.FleaNet!.Net, 150, 200);

        var snap = new CatalogSnapshot { ModeId = "pvp-season", Market = parsed.Market, Items = parsed.Items, FetchedAt = Now };
        var cards = new CardBuilder(new CatalogContext(snap, () => Now), null, () => Now);
        Assert.Equal("€200", cards.FleaRow(summary).Value);
        Assert.StartsWith("€", cards.FleaNetRow(summary)!.Value);
        Assert.Contains("€", CardBuilder.PerSlotRow(summary)!.Value);
        var stack = StackValues.For(summary, 3)!;
        Assert.Contains("€", CardBuilder.StackRow("Stack", stack, summary, true)!.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[\"RUB\"]")]
    [InlineData("[\"RUB\",\"EUR\"]")]
    public void Rouble_and_legacy_markets_stay_in_roubles(string? currencies)
    {
        var item = Parse(currencies, price: 20000).Items["item1"];
        Assert.Equal("RUB", item.FleaCurrency);
        Assert.Equal("₽20,000", item.FormatFlea(item.Avg24hPrice!.Value));
    }

    [Fact]
    public void Unknown_exchange_rate_does_not_compare_euros_with_roubles()
    {
        var parsed = Parse("[\"EUR\"]", euroItem: false);
        var item = parsed.Items["item1"];
        Assert.Null(item.FleaToRub(200));
        var summary = new PriceCalculator(parsed.Market, () => Now).Summarize(item);
        Assert.Null(summary.FleaNet);
        Assert.Equal(SaleRoute.Trader, summary.PerSlot!.Route);
        Assert.Equal("€200", item.FormatFlea(200));
    }

    [Fact]
    public void History_and_sparkline_use_only_the_latest_currency()
    {
        long T(int h) => Now.AddHours(-h).ToUnixTimeMilliseconds();
        using var doc = JsonDocument.Parse($$$"""
        {"data":[
          {"timestamp":{{{T(72)}}},"price":20000,"priceMin":19000},
          {"timestamp":{{{T(48)}}},"price":19000,"priceMin":18000,"currency":"RUB"},
          {"timestamp":{{{T(24)}}},"price":200,"priceMin":190,"currency":"EUR"},
          {"timestamp":{{{T(1)}}},"price":220,"priceMin":210,"currency":"eur"}
        ]}
        """);
        var points = FeedParser.ParsePriceHistory(doc);
        Assert.Equal(new string?[] { null, "RUB", "EUR", "EUR" }, points.Select(p => p.Currency));
        Assert.Equal(new long?[] { 200, 220 }, FleaCurrency.Consistent(points, "EUR").Select(p => p.Average));
        Assert.Empty(FleaCurrency.Consistent(points, "RUB"));

        var spark = PriceSparkline.Build(points, Now, "EUR")!;
        Assert.Equal("EUR", spark.Currency);
        Assert.Equal(10, spark.ChangePercent, 6);
        Assert.Equal(2, spark.Points.Count);
        Assert.Null(PriceSparkline.Build(points, Now, "RUB"));
        Assert.Null(PriceSparkline.Build(points.Take(3), Now, "EUR"));
    }

    [Fact]
    public void Euro_48h_trend_is_hidden_during_the_currency_switch()
    {
        var item = Parse("[\"EUR\"]").Items["item1"];
        Assert.Null(FleaCurrency.Change48h(item, FleaCurrency.SeasonalEuroStart.AddDays(1)));
        Assert.Equal(12, FleaCurrency.Change48h(item, Now));
        var rub = Parse(null).Items["item1"];
        Assert.Equal(12, FleaCurrency.Change48h(rub, FleaCurrency.SeasonalEuroStart.AddDays(1)));
    }

    [Fact]
    public void Catalog_cache_keeps_currency_and_migrates_legacy_seasonal_cache()
    {
        var dir = Directory.CreateTempSubdirectory("currency");
        try
        {
            var store = new CatalogStore(new AppPaths(dir.FullName));
            var parsed = Parse("[\"EUR\"]");
            store.Save(new CatalogSnapshot { ModeId = "pvp-season", Market = parsed.Market, Items = parsed.Items, FetchedAt = Now });
            var loaded = store.TryLoad("pvp-season", out _)!;
            Assert.Equal("EUR", loaded.Items["item1"].FleaCurrency);
            Assert.Equal(100, loaded.Items["item1"].FleaRubRate);

            var legacy = Parse(null);
            store.Save(new CatalogSnapshot { ModeId = "pvp-season", Market = legacy.Market! with { Currency = null }, Items = legacy.Items, FetchedAt = Now });
            Assert.Equal("EUR", store.TryLoad("pvp-season", out _)!.Items["item1"].FleaCurrency);

            store.Save(new CatalogSnapshot { ModeId = "regular", Market = Parse(null).Market, Items = Parse(null).Items, FetchedAt = Now });
            Assert.Equal("RUB", store.TryLoad("regular", out _)!.Items["item1"].FleaCurrency);
        }
        finally { dir.Delete(true); }
    }

    private sealed class Handler : HttpMessageHandler
    {
        public byte[] Bytes = Array.Empty<byte>();
        public bool Fail;
        public int Hits;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Hits++;
            if (Fail) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) });
        }
    }

    [Fact]
    public async Task Icons_from_before_the_patch_are_downloaded_again_once()
    {
        var dir = Directory.CreateTempSubdirectory("icons");
        try
        {
            var oldPng = IconImageCodec.EncodePng(new RgbImage(8, 8));
            var newPng = IconImageCodec.EncodePng(new RgbImage(12, 12));
            File.WriteAllBytes(Path.Combine(dir.FullName, "a.img"), oldPng);
            File.WriteAllBytes(Path.Combine(dir.FullName, "b.img"), oldPng);
            var a = new CatalogItem { Id = "a", Name = "A", IconLink = "https://example.test/a.png" };
            var b = new CatalogItem { Id = "b", Name = "B", IconLink = "https://example.test/b.png" };
            var h = new Handler { Bytes = newPng, Fail = true };
            using var http = new HttpClient(h);

            using (var offline = new ItemIconCache(dir.FullName, http))
                Assert.Equal(8, (await offline.GetAsync(b))!.Width); // offline fallback

            h.Fail = false;
            h.Hits = 0;
            using (var online = new ItemIconCache(dir.FullName, http))
            {
                Assert.Equal(12, (await online.GetAsync(a))!.Width);
                Assert.Equal(1, h.Hits);
            }
            using (var again = new ItemIconCache(dir.FullName, http))
            {
                Assert.Equal(12, (await again.GetAsync(a))!.Width);
                Assert.Equal(1, h.Hits); // not invalidated again
            }
        }
        finally { dir.Delete(true); }
    }
}
