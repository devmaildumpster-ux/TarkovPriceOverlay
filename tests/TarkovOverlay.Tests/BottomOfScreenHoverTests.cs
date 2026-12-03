using TarkovOverlay.Core.Detection;
using TarkovOverlay.Core.Geometry;
using TarkovOverlay.Tests.Fixtures;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>
/// Docs-case keys near the bottom of a 1920×1080 screen (cursor y 903–949): the capture rect is clamped to the monitor, the
/// tooltip sits above-right of the pointer (interior ≈ +12,−49 from it, as in overlay.log: "tooltip 145x37 at 312,151").
/// </summary>
public class BottomOfScreenHoverTests
{
    [Theory]
    [InlineData(930, 927, "Rus Post car key", 145)]
    [InlineData(985, 949, "Rus Post car key", 145)]
    [InlineData(1069, 903, "Store safe key", 128)]
    [InlineData(934, 931, "Rus Post car key", 145)]
    public void Tooltip_above_the_pointer_near_the_screen_bottom_is_found_in_the_clamped_first_capture(int cx, int cy, string title, int width)
    {
        var screen = new SyntheticScene(1920, 1080, 1.0, seed: 31, inventory: false);
        screen.Image.Fill(new PixelRect(0, 0, 1920, 1080), 52, 54, 50);          // blurred stash backdrop
        // Docs window (4 cols × 64 px) whose bottom edge is near the screen bottom, plus the container strip below it.
        int winX = cx - 64 / 2 - 20, winY = cy - 3 * 64 - 40;
        screen.Image.Fill(new PixelRect(winX - 1, winY - 29, 4 * 64 + 10, 4 * 64 + 40), 118, 120, 118);
        screen.Image.Fill(new PixelRect(winX, winY - 28, 4 * 64 + 8, 4 * 64 + 38), 14, 14, 14);
        for (int i = 0; i <= 4; i++)
            for (int k = 0; k <= 4 * 64; k++) { screen.Image.Set(winX + i * 64, winY + k, 70, 72, 70); screen.Image.Set(winX + k, winY + i * 64, 70, 72, 70); }
        screen.Image.Fill(new PixelRect(0, 1060, 1920, 20), 40, 38, 30);         // container strip along the bottom
        // Tooltip as Tarkov places it: right of and above the pointer, overlapping the grid.
        var tip = new PixelRect(cx + 12, cy - 49, width, 37);
        screen.Image.Fill(tip.Inflate(1), 82, 89, 90);
        screen.Image.Fill(tip, 0, 0, 0);
        int tw = screen.TextWidth(title, 2), th = screen.TextHeight(2);
        screen.DrawText(tip.X + (tip.Width - tw) / 2, tip.Y + (tip.Height - th) / 2, title, 2, 160);

        var monitor = new MonitorSnapshot(new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 1.0);
        var rect = CaptureGeometry.First(cx, cy, monitor);
        Assert.Equal(1080, rect.Bottom);                    // clamped at the bottom
        Assert.True(rect.Height < 480);
        var det = TooltipDetector.Detect(screen.Image.Crop(rect), cx - rect.X, cy - rect.Y, 1.0, wideRetry: false);
        Assert.Equal(DetectionStatus.Found, det.Status);
        Assert.Equal(tip.Offset(-rect.X, -rect.Y), det.Best!.Interior);
    }
}
