using TarkovOverlay.Core.Detection;
using TarkovOverlay.Core.Geometry;
using TarkovOverlay.Core.Matching;
using TarkovOverlay.Core.Recognition;
using TarkovOverlay.Tests.Fixtures;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>
/// 1.4.1: short / narrow item tooltips (Bolts, Awl, F-1, MRE, CAT, CMS, Milk, MP5, …) must still be
/// captured, detected and matched, without turning HUD words (OK, Buy, All, PvE, PMC, …) into cards.
/// FIXTURE KIND: synthetic inventory + CaptureGeometry math + LiveCatalog names.
/// </summary>
public class ShortTooltipCaptureTests
{
    static MonitorSnapshot Mon1080() =>
        new(new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 1.0);

    [Theory]
    [InlineData("Awl")]
    [InlineData("Bolts")]
    [InlineData("Soap")]
    [InlineData("F-1")]
    [InlineData("AI-2")]
    [InlineData("MRE")]
    [InlineData("CAT")]
    [InlineData("CMS")]
    [InlineData("Milk")]
    [InlineData("MP5")]
    [InlineData("TT")]
    public void NarrowShortTooltip_NearCursor_IsFound(string title)
    {
        var scene = new SyntheticScene(820, 480, 1.0, seed: 11);
        int cx = (int)CaptureGeometry.FirstLeftDip, cy = (int)CaptureGeometry.FirstAboveDip;
        var tip = scene.DrawTooltip(cx + 10, cy + 16, title);
        Assert.InRange(tip.Width, 28, 80);
        var r = TooltipDetector.Detect(scene.Image, cx, cy, 1.0, wideRetry: false);
        Assert.Equal(DetectionStatus.Found, r.Status);
        Assert.Equal(tip, r.Best!.Interior);
    }

    [Fact]
    public void NarrowShortTooltip_WithExtraSidePadding_IsNotRejectedAsScattered()
    {
        // A 3-letter title in a ~70 px box can sit under the old 0.45 text-width fraction.
        var scene = new SyntheticScene(820, 480, 1.0, seed: 12);
        int cx = 300, cy = 200;
        int x = cx + 12, y = cy + 18;
        // Manual 70×36 interior, 16 px of side pad around "F-1".
        var interior = new PixelRect(x, y, 70, 36);
        scene.Image.Fill(interior.Inflate(1), 118, 120, 118);
        scene.Image.Fill(interior, 9, 10, 10);
        scene.DrawText(x + 16, y + 11, "F-1", 2, 236);
        var r = TooltipDetector.Detect(scene.Image, cx, cy, 1.0, false);
        Assert.Equal(DetectionStatus.Found, r.Status);
        Assert.Equal(interior, r.Best!.Interior);
        Assert.True((double)r.Best.TextBounds.Width / interior.Width < 0.45);
        Assert.True((double)r.Best.TextBounds.Width / interior.Width >= 0.28);
    }

    [Fact]
    public void ShortTooltip_180PxAboveCursor_MissesOldCrop_HitsNewFirstCapture()
    {
        var desk = new SyntheticScene(1920, 1080, 1.0, seed: 13);
        int cx = 960, cy = 540;
        var tip = desk.DrawTooltip(cx - 8, cy - 180, "Bolts");
        var oldFirst = new PixelRect(cx - 245, cy - 125, 670, 360);
        Assert.False(oldFirst.Contains(tip.X, tip.Y), "the 1.4.0 crop must miss a tooltip 180 px above the cursor");

        var oldImg = desk.Image.Crop(oldFirst);
        var missed = TooltipDetector.Detect(oldImg, 245, 125, 1.0, false);
        Assert.NotEqual(DetectionStatus.Found, missed.Status);

        var first = CaptureGeometry.First(cx, cy, Mon1080());
        Assert.True(first.Contains(tip.X, tip.Y));
        Assert.True(first.Contains(tip.Right - 1, tip.Bottom - 1));
        var img = desk.Image.Crop(first);
        var r = TooltipDetector.Detect(img, cx - first.X, cy - first.Y, 1.0, false);
        Assert.Equal(DetectionStatus.Found, r.Status);
        Assert.Equal(tip.Offset(-first.X, -first.Y), r.Best!.Interior);
    }

    [Theory]
    [InlineData(-90, -20, "Awl")]   // left of the cursor, slightly above
    [InlineData(40, -160, "CMS")]  // further above and a little to the right
    [InlineData(-40, 40, "MRE")]   // below-left
    public void ShortTooltip_OffsetFromCursor_IsInsideFirstCaptureAndFound(int dx, int dy, string title)
    {
        var desk = new SyntheticScene(1920, 1080, 1.0, seed: 14);
        int cx = 900, cy = 500;
        var tip = desk.DrawTooltip(cx + dx, cy + dy, title);
        var first = CaptureGeometry.First(cx, cy, Mon1080());
        Assert.True(first.Contains(tip.X, tip.Y) && first.Contains(tip.Right - 1, tip.Bottom - 1), tip.ToString());
        var img = desk.Image.Crop(first);
        var r = TooltipDetector.Detect(img, cx - first.X, cy - first.Y, 1.0, false);
        Assert.Equal(DetectionStatus.Found, r.Status);
        Assert.Equal(tip.Offset(-first.X, -first.Y), r.Best!.Interior);
    }

    [Fact]
    public void ShortTooltip_UnderThePointer_StillFindsTheTitle()
    {
        var scene = new SyntheticScene(820, 480, 1.0, seed: 15, inventory: false);
        int cx = 300, cy = 200;
        var tip = scene.DrawTooltip(cx - 2, cy - 2, "Awl");
        // Painted pointer (white body, black outline) overlapping the first letters.
        for (int y = cy; y < cy + 14; y++)
            for (int x = cx; x < cx + 9; x++)
            {
                bool outline = x == cx || y == cy || x == cx + 8 || y == cy + 13;
                if (outline) scene.Image.Set(x, y, 0, 0, 0);
                else scene.Image.Set(x, y, 255, 255, 255);
            }
        var r = TooltipDetector.Detect(scene.Image, cx, cy, 1.0, false);
        Assert.Equal(DetectionStatus.Found, r.Status);
        Assert.Equal(tip, r.Best!.Interior);
        Assert.True(r.Best.TextBounds.Width >= 8);
    }

    [Fact]
    public void InventoryWithoutTooltip_IsStillNotATooltip()
    {
        var scene = new SyntheticScene(820, 480, 1.0, seed: 7);
        var r = TooltipDetector.Detect(scene.Image, 300, 200, 1.0, false);
        Assert.Equal(DetectionStatus.NotFound, r.Status);
        Assert.Equal(DetectionStatus.NotFound, TooltipDetector.Detect(scene.Image, 300, 200, 1.0, true).Status);
    }

    [Fact]
    public void SmallPanel_IsPaddedForOcr()
    {
        var panel = new RgbImage(40, 28);
        panel.Fill(new PixelRect(0, 0, 40, 28), 9, 10, 10);
        Assert.True(HoverRecognizer.IsSmallTitlePanel(panel.Width, panel.Height));
        var padded = HoverRecognizer.PrepareForOcr(panel);
        Assert.Equal(40 + 2 * HoverRecognizer.SmallPanelPad, padded.Width);
        Assert.Equal(28 + 2 * HoverRecognizer.SmallPanelPad, padded.Height);
        var wide = new RgbImage(180, 50);
        wide.Fill(new PixelRect(0, 0, 180, 50), 9, 10, 10);
        Assert.Same(wide, HoverRecognizer.PrepareForOcr(wide));
    }

    [Theory]
    [InlineData("Bolts", "57347c5b245977448d35f6e1")]
    [InlineData("Awl", "62a0a098de7ac8199358053b")]
    [InlineData("Soap", "5c13cd2486f774072c757944")]
    [InlineData("MRE ration pack", "590c5f0d86f77413997acfab")]
    [InlineData("Pack of milk", "575146b724597720a27126d5")]
    [InlineData("F-1 hand grenade", "5710c24ad2720bc3458b45a3")]
    [InlineData("AI-2 medkit", "5755356824597772cb798962")]
    [InlineData("CAT hemostatic tourniquet", "60098af40accd37ef2175f27")]
    [InlineData("CMS surgical kit", "5d02778e86f774203e7dedbe")]
    public void ShortCatalogNames_VerifyAsAFullCard(string text, string id)
    {
        var m = LiveCatalog.RegularContext.Items.Match(text);
        Assert.Equal(MatchKind.Verified, m.Kind);
        Assert.Equal(id, m.Single!.Id);
    }

    [Theory]
    [InlineData("F-1")]
    [InlineData("TT")]
    [InlineData("PM")]
    [InlineData("5-7")]
    [InlineData("MRE")]
    [InlineData("CAT")]
    [InlineData("CMS")]
    [InlineData("AI-2")]
    [InlineData("Milk")]
    [InlineData("MP5")]
    public void ShortIconNames_OfferACard_NotNoMatch(string text)
    {
        var m = LiveCatalog.RegularContext.Items.Match(text);
        Assert.True(m.Kind is MatchKind.PossibleStrong or MatchKind.Several, $"{text} -> {m.Kind} {m.Repair}");
        Assert.NotEmpty(m.Items);
    }

    [Theory]
    [InlineData("OK")]
    [InlineData("ok")]
    [InlineData("Buy")]
    [InlineData("All")]
    [InlineData("PvE")]
    [InlineData("PvP")]
    [InlineData("PMC")]
    [InlineData("LVL")]
    [InlineData("EXP")]
    [InlineData("KG")]
    [InlineData("RUB")]
    [InlineData("USD")]
    [InlineData("EUR")]
    [InlineData("Sell")]
    [InlineData("FPS")]
    public void UiChromeWords_DoNotBecomeCards(string text)
    {
        var m = LiveCatalog.RegularContext.Items.Match(text);
        Assert.Equal(MatchKind.None, m.Kind);
        Assert.Empty(m.Items);
    }
}
