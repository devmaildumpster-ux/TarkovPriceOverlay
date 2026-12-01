using TarkovOverlay.Maps.Extracts;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class ExitListWoodsTests
{
    private static readonly (string Id, string Name)[] WoodsPool =
    {
        ("1", "Friendship Bridge (Co-Op)"),
        ("2", "ZB-014"),
        ("3", "Bridge V-Ex"),
        ("4", "Outskirts"),
        ("5", "Power Line Passage (Flare)"),
        ("6", "UN Roadblock"),
        ("7", "RUAF Gate"),
        ("8", "Railway Bridge to Tarkov"),
        ("t1", "Transit to Factory"),
        ("t2", "Transit to Reserve"),
        ("t3", "Transit to Lighthouse"),
        ("t4", "Transit to Customs"),
    };

    private static readonly string[] ScreenshotLines =
    {
        "Find an extraction point    0:34:32",
        "EXFIL01  Friendship Bridge (Co-Op)",
        "EXFIL02  ZB-014      ??:??:??",
        "EXFIL03  Bridge V-Ex      ??:??:??",
        "EXFIL04  Outskirts",
        "EXFIL05  Power Line Passage (Flare)",
        "TRANSIT01  Transit to Factory   0:00:33",
        "TRANSIT02  Transit to Reserve   0:00:33",
        "TRANSIT03  Transit to Lighthouse   0:00:33",
        "TRANSIT04  Transit to Customs   0:00:33",
    };

    [Fact]
    public void Clean_woods_screenshot_lines_mark_all_five_and_infer_pmc()
    {
        Assert.Equal(PlayerSide.Pmc, ExitListMatcher.InferPlayerSide(ScreenshotLines));
        var names = ExitListMatcher.MatchLines(ScreenshotLines, WoodsPool).Select(m => m.ExtractName).ToHashSet();
        foreach (var n in new[] { "Friendship Bridge (Co-Op)", "ZB-014", "Bridge V-Ex", "Outskirts", "Power Line Passage (Flare)" })
            Assert.Contains(n, names);
        Assert.DoesNotContain("UN Roadblock", names);
        Assert.DoesNotContain("RUAF Gate", names);
    }

    [Theory]
    [InlineData("EXFIL02 70-014 ??:??:??")]
    [InlineData("EXFIL@2 28-014")]
    [InlineData("EXFIL02 20-014")]
    [InlineData("EXIT02 ZB-014")]
    public void Zb014_matches_common_ocr_lookalikes(string line)
    {
        var ms = ExitListMatcher.MatchLines(new[] { line }, WoodsPool);
        Assert.Contains(ms, m => m.ExtractName == "ZB-014");
    }

    [Fact]
    public void Gate_0_is_not_confused_with_gate_8()
    {
        var pool = new[] { ("0", "Gate 0"), ("8", "Gate 8"), ("2", "Gate 2") };
        var g0 = ExitListMatcher.MatchLines(new[] { "EXFIL01 Gate 0" }, pool);
        Assert.Single(g0);
        Assert.Equal("Gate 0", g0[0].ExtractName);
        var g8 = ExitListMatcher.MatchLines(new[] { "EXFIL01 Gate 8" }, pool);
        Assert.Single(g8);
        Assert.Equal("Gate 8", g8[0].ExtractName);
    }

    [Fact]
    public void Garbled_short_names_and_power_line_still_resolve()
    {
        var lines = new[]
        {
            "EXFILO! Friendship Bridge (Co-Op)",
            "EXFIL@2 70-014             27:27:27",
            "EXFIL@3 Bridge V-x                  22:27:27",
            "EXFILO4 outskirts",
            "EXFIL@5 Power ine Passage (Flare)",
        };
        var names = ExitListMatcher.MatchLines(lines, WoodsPool).Select(m => m.ExtractName).ToHashSet();
        foreach (var n in new[] { "Friendship Bridge (Co-Op)", "ZB-014", "Bridge V-Ex", "Outskirts", "Power Line Passage (Flare)" })
            Assert.Contains(n, names);
    }
}
