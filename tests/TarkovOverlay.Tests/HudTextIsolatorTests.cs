using TarkovOverlay.Core.Detection;
using Xunit;

namespace TarkovOverlay.Tests;

public class HudTextIsolatorTests
{
    [Fact]
    public void Exit_list_region_covers_header_plus_nine_rows_at_1080p()
    {
        var r = HudTextIsolator.ExitListRegion(new PixelRect(0, 0, 1920, 1080));
        Assert.Equal((int)(1920 * 0.62), r.X);
        Assert.Equal((int)(1920 * 0.38), r.Width);
        Assert.Equal((int)(1080 * 0.55), r.Height);
        Assert.True(r.Height >= 526, $"region height {r.Height} should fit a 526 px Woods list");
    }

    [Fact]
    public void FindExitListPanel_returns_the_lime_header_and_rows_below()
    {
        var img = new RgbImage(729, 594);
        img.Fill(new PixelRect(0, 0, 729, 594), 30, 40, 20);
        img.Fill(new PixelRect(141, 4, 434, 54), 90, 200, 20);
        var panel = HudTextIsolator.FindExitListPanel(img);
        Assert.NotNull(panel);
        Assert.InRange(panel!.Value.X, 130, 145);
        Assert.InRange(panel.Value.Y, 0, 8);
        Assert.True(panel.Value.Right >= 720);
        Assert.True(panel.Value.Height >= 54 + 24 * 8);
    }

    [Fact]
    public void Threshold_keeps_muted_grey_glyphs_solid()
    {
        var img = new RgbImage(40, 20);
        img.Fill(new PixelRect(0, 0, 40, 20), 12, 14, 16);
        img.Fill(new PixelRect(5, 5, 12, 8), 165, 165, 165);
        var th = HudTextIsolator.ThresholdBrightText(img);
        var (r, g, b) = th.Get(8, 8);
        Assert.Equal(255, r);
        var bg = th.Get(1, 1);
        Assert.Equal(0, bg.R);
    }
}
