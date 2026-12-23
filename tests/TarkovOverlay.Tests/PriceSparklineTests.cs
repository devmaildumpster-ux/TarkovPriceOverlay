using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Economics;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>1.9.0-beta.1: 7-day price sparkline data and history cache.</summary>
public class PriceSparklineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static FeedParser.PricePoint P(double hoursAgo, long? avg) => new(Now.AddHours(-hoursAgo), avg, avg);

    [Fact]
    public void Rising_Series_Is_Normalized_Up()
    {
        var d = PriceSparkline.Build(new[] { P(72, 100), P(48, 110), P(24, 120), P(1, 140) }, Now)!;
        Assert.Equal(SparkDirection.Up, d.Direction);
        Assert.Equal(40, d.ChangePercent, 6);
        Assert.Equal("+40% 7d", d.ChangeText);
        Assert.Equal(0, d.Points[0].X, 6);
        Assert.Equal(1, d.Points[^1].X, 6);
        Assert.Equal(1, d.Points[0].Y, 6);   // lowest price at the bottom
        Assert.Equal(0, d.Points[^1].Y, 6);   // highest price at the top
        Assert.All(d.Points, p => { Assert.InRange(p.X, 0, 1); Assert.InRange(p.Y, 0, 1); });
    }

    [Fact]
    public void Falling_Series_Is_Down()
    {
        var d = PriceSparkline.Build(new[] { P(100, 200_000), P(10, 184_000) }, Now)!;
        Assert.Equal(SparkDirection.Down, d.Direction);
        Assert.Equal(-8, d.ChangePercent, 6);
        Assert.Equal("-8% 7d", d.ChangeText);
    }

    [Fact]
    public void Small_Change_Is_Flat()
    {
        var d = PriceSparkline.Build(new[] { P(100, 1000), P(10, 1005) }, Now)!;
        Assert.Equal(SparkDirection.Flat, d.Direction);
    }

    [Fact]
    public void Identical_Prices_Draw_A_Flat_Middle_Line()
    {
        var d = PriceSparkline.Build(new[] { P(100, 5000), P(50, 5000), P(1, 5000) }, Now)!;
        Assert.Equal(SparkDirection.Flat, d.Direction);
        Assert.Equal(0, d.ChangePercent, 6);
        Assert.Equal("± 0% 7d", d.ChangeText);
        Assert.All(d.Points, p => Assert.Equal(0.5, p.Y, 6));
        Assert.All(d.Points, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
    }

    [Fact]
    public void Empty_Single_Or_Null_History_Has_No_Sparkline()
    {
        Assert.Null(PriceSparkline.Build((IEnumerable<FeedParser.PricePoint>?)null, Now));
        Assert.Null(PriceSparkline.Build(Array.Empty<FeedParser.PricePoint>(), Now));
        Assert.Null(PriceSparkline.Build(new[] { P(3, 100) }, Now));
    }

    [Fact]
    public void Points_Outside_The_Week_Or_Without_Price_Are_Ignored()
    {
        var pts = new[] { P(24 * 9, 10), P(24 * 8, 20), P(50, null), P(40, 0), P(30, 100), P(2, 150) };
        var week = PriceSparkline.Week(pts, Now);
        Assert.Equal(2, week.Count);
        var d = PriceSparkline.Build(pts, Now)!;
        Assert.Equal(50, d.ChangePercent, 6);
        Assert.Null(PriceSparkline.Build(new[] { P(24 * 9, 10), P(3, 100) }, Now));
    }

    [Fact]
    public void Unordered_Input_Is_Sorted_By_Time()
    {
        var d = PriceSparkline.Build(new[] { P(1, 150), P(100, 100), P(50, 120) }, Now)!;
        Assert.Equal(50, d.ChangePercent, 6);
        Assert.True(d.Points[0].X <= d.Points[1].X && d.Points[1].X <= d.Points[2].X);
    }

    [Fact]
    public void Long_Series_Is_Thinned_Keeping_Ends()
    {
        var pts = Enumerable.Range(0, 300).Select(i => P(160 - i * 0.5, 1000 + i)).ToArray();
        var d = PriceSparkline.Build(pts, Now)!;
        Assert.True(d.Points.Count <= PriceSparkline.MaxPoints);
        Assert.Equal(0, d.Points[0].X, 6);
        Assert.Equal(1, d.Points[^1].X, 6);
    }

    [Theory]
    [InlineData(14.2, "+14% 7d")]
    [InlineData(-8.4, "-8.4% 7d")]
    [InlineData(3.26, "+3.3% 7d")]
    [InlineData(0.2, "± 0% 7d")]
    [InlineData(-0.3, "± 0% 7d")]
    [InlineData(125.4, "+125% 7d")]
    public void Change_Text_Formats(double pct, string expected) => Assert.Equal(expected, PriceSparkline.FormatChange(pct));

    // ---------------- cache ----------------

    private sealed class Clock { public DateTimeOffset T = Now; }

    [Fact]
    public async Task Cache_Hit_Avoids_Refetch_Until_Ttl_Expires()
    {
        var clock = new Clock();
        int calls = 0;
        var cache = new PriceHistoryCache((m, id, ct) => { Interlocked.Increment(ref calls); return Task.FromResult<List<FeedParser.PricePoint>?>(new() { P(1, 100) }); }, () => clock.T);
        Assert.False(cache.TryGet("regular", "a", out _));
        Assert.Single((await cache.GetAsync("regular", "a"))!);
        Assert.True(cache.TryGet("regular", "a", out var hit));
        Assert.Single(hit!);
        await cache.GetAsync("regular", "a");
        Assert.Equal(1, calls);
        // different mode / item = different key
        await cache.GetAsync("pve", "a");
        await cache.GetAsync("regular", "b");
        Assert.Equal(3, calls);
        clock.T += PriceHistoryCache.DefaultTtl + TimeSpan.FromSeconds(1);
        Assert.False(cache.TryGet("regular", "a", out _));
        await cache.GetAsync("regular", "a");
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task Concurrent_Requests_Share_One_Fetch()
    {
        int calls = 0;
        var gate = new TaskCompletionSource<List<FeedParser.PricePoint>?>();
        var cache = new PriceHistoryCache((m, id, ct) => { Interlocked.Increment(ref calls); return gate.Task; });
        var tasks = Enumerable.Range(0, 8).Select(_ => cache.GetAsync("regular", "x")).ToArray();
        await Task.Delay(50);
        gate.SetResult(new() { P(2, 10), P(1, 12) });
        var results = await Task.WhenAll(tasks);
        Assert.Equal(1, calls);
        Assert.All(results, r => Assert.Equal(2, r!.Count));
    }

    [Fact]
    public async Task Caller_Cancel_Stops_Waiting_But_Fetch_Still_Fills_Cache()
    {
        var gate = new TaskCompletionSource<List<FeedParser.PricePoint>?>();
        int calls = 0;
        var cache = new PriceHistoryCache((m, id, ct) => { Interlocked.Increment(ref calls); return gate.Task; });
        using var cts = new CancellationTokenSource();
        var t = cache.GetAsync("regular", "y", cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
        gate.SetResult(new() { P(1, 5) });
        for (int i = 0; i < 100 && !cache.TryGet("regular", "y", out _); i++) await Task.Delay(10);
        Assert.True(cache.TryGet("regular", "y", out var pts));
        Assert.Single(pts!);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Failures_Are_Cached_Briefly_Then_Retried()
    {
        var clock = new Clock();
        int calls = 0;
        var cache = new PriceHistoryCache((m, id, ct) => { Interlocked.Increment(ref calls); return calls == 1 ? Task.FromResult<List<FeedParser.PricePoint>?>(null) : throw new HttpRequestException("down"); }, () => clock.T);
        Assert.Null(await cache.GetAsync("regular", "z"));
        Assert.True(cache.TryGet("regular", "z", out var none));
        Assert.Null(none);
        Assert.Null(await cache.GetAsync("regular", "z"));
        Assert.Equal(1, calls);
        clock.T += PriceHistoryCache.FailureTtl + TimeSpan.FromSeconds(1);
        Assert.Null(await cache.GetAsync("regular", "z")); // exception is swallowed -> null
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Sparkline_Setting_Defaults_On_And_RoundTrips()
    {
        Assert.True(new TarkovOverlay.Core.Settings.AppSettings().CardShowSparkline);
        var s = System.Text.Json.JsonSerializer.Deserialize<TarkovOverlay.Core.Settings.AppSettings>("{\"CardShowSparkline\":false}")!;
        Assert.False(s.CardShowSparkline);
    }
}
