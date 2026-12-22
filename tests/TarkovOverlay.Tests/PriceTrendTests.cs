using System.Text.Json;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Economics;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>Flea price trend (changeLast48hPercent from the bulk items feed).</summary>
public class PriceTrendTests
{
    [Theory]
    [InlineData(28.0, "▲ +28% vs 48h")]
    [InlineData(9.6, "▲ +10% vs 48h")]
    [InlineData(-22.4, "▼ -22% vs 48h")]
    [InlineData(3.0, "± 3% vs 48h")]
    [InlineData(-4.9, "± -5% vs 48h")]
    [InlineData(0.2, "± 0% vs 48h")]
    public void Formats_Arrow_Sign_And_Window(double pct, string expected) => Assert.Equal(expected, PriceTrend.Format48h(pct));

    [Fact]
    public void Missing_Or_Insane_Values_Show_Nothing()
    {
        Assert.Null(PriceTrend.Format48h(null));
        Assert.Null(PriceTrend.Format48h(double.NaN));
        Assert.Null(PriceTrend.Format48h(double.PositiveInfinity));
        Assert.Null(PriceTrend.Format48h(90800)); // near-zero old price in the feed
        Assert.Null(PriceTrend.Format7d(null));
    }

    [Theory]
    [InlineData(0.0, TrendMove.Flat, TrendStrength.Quiet)]
    [InlineData(4.9, TrendMove.Flat, TrendStrength.Quiet)]
    [InlineData(5.0, TrendMove.Up, TrendStrength.Notable)]
    [InlineData(-7.0, TrendMove.Down, TrendStrength.Notable)]
    [InlineData(10.0, TrendMove.Up, TrendStrength.Big)]
    [InlineData(-35.0, TrendMove.Down, TrendStrength.Big)]
    public void Classifies_Move_And_Strength(double pct, TrendMove move, TrendStrength strength)
    {
        Assert.Equal(move, PriceTrend.Move(pct));
        Assert.Equal(strength, PriceTrend.Strength(pct));
    }

    [Fact]
    public void Seven_Day_Comparison_Uses_History_Average()
    {
        var pct = PriceTrend.Versus7d(120, new double?[] { 100, 100, null, 0, 100 });
        Assert.NotNull(pct);
        Assert.Equal(20, pct!.Value, 6);
        Assert.Equal("▲ +20% vs 7d avg", PriceTrend.Format7d(pct));
        Assert.Null(PriceTrend.Versus7d(120, new double?[] { 100 }));
        Assert.Null(PriceTrend.Versus7d(null, new double?[] { 100, 100 }));
    }

    [Fact]
    public void Feed_Parser_Reads_ChangeLast48hPercent_And_Tolerates_Missing()
    {
        using var doc = JsonDocument.Parse("""
        {"data":{"items":[
          {"id":"ida","name":"a Name","changeLast48hPercent":24.54,"avg24hPrice":1000},
          {"id":"idb","name":"b Name","changeLast48hPercent":null},
          {"id":"idc","name":"c Name"}
        ]}}
        """);
        var parsed = FeedParser.ParseItems(doc, null);
        Assert.Equal(24.54, parsed.Items["ida"].ChangeLast48hPercent);
        Assert.Null(parsed.Items["idb"].ChangeLast48hPercent);
        Assert.Null(parsed.Items["idc"].ChangeLast48hPercent);
    }

    [Fact]
    public void Trend_Setting_Defaults_On()
    {
        var s = new TarkovOverlay.Core.Settings.AppSettings();
        Assert.True(s.CardShowTrend);
        Assert.True(TarkovOverlay.Core.Presentation.CardOptions.From(s, null).ShowTrend);
    }
}
