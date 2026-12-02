using TarkovOverlay.Maps.Geometry;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>1.6.3: the map hover card stays inside the viewport and off the marker, so it cannot cover another popup.</summary>
public class HoverCardPlacementTests
{
    private const double W = 280, H = 200, ViewW = 800, ViewH = 600;
    private const double Gx = HoverCardPlacement.DefaultGapX, Gy = HoverCardPlacement.DefaultGapY, M = HoverCardPlacement.DefaultMargin;

    [Fact]
    public void Prefers_below_right_of_the_cursor_when_there_is_room()
    {
        var (x, y) = HoverCardPlacement.Place(W, H, 200, 150, ViewW, ViewH);
        Assert.Equal(200 + Gx, x);
        Assert.Equal(150 + Gy, y);
        Assert.True(HoverCardPlacement.Fits(x, y, W, H, ViewW, ViewH));
    }

    [Fact]
    public void Flips_to_the_left_near_the_right_edge()
    {
        double ax = ViewW - 20, ay = 200;
        var (x, y) = HoverCardPlacement.Place(W, H, ax, ay, ViewW, ViewH);
        Assert.Equal(ax - Gx - W, x);
        Assert.Equal(ay + Gy, y);
        Assert.True(HoverCardPlacement.Fits(x, y, W, H, ViewW, ViewH));
        Assert.True(x + W <= ViewW - M);
    }

    [Fact]
    public void Flips_above_near_the_bottom_edge()
    {
        double ax = 200, ay = ViewH - 20;
        var (x, y) = HoverCardPlacement.Place(W, H, ax, ay, ViewW, ViewH);
        Assert.Equal(ax + Gx, x);
        Assert.Equal(ay - Gy - H, y);
        Assert.True(HoverCardPlacement.Fits(x, y, W, H, ViewW, ViewH));
        Assert.True(y + H <= ViewH - M);
    }

    [Fact]
    public void Flips_above_left_in_the_bottom_right_corner()
    {
        var (x, y) = HoverCardPlacement.Place(W, H, ViewW - 10, ViewH - 10, ViewW, ViewH);
        Assert.True(HoverCardPlacement.Fits(x, y, W, H, ViewW, ViewH));
        Assert.True(x + W <= ViewW - M);
        Assert.True(y + H <= ViewH - M);
        Assert.Equal(ViewW - 10 - Gx - W, x);
        Assert.Equal(ViewH - 10 - Gy - H, y);
    }

    [Fact]
    public void Two_cards_at_the_old_shared_cursor_offset_overlap()
    {
        // The pre-1.6.3 map drew a text tooltip at cursor+(16,12) and the wiki/docs picture card at
        // cursor+(18,12). Those two boxes covered each other (the picture sat on the text).
        double ax = 200, ay = 150;
        Assert.True(HoverCardPlacement.Overlaps(ax + 18, ay + 12, 284, 220, new MapRect(ax + 16, ay + 12, 240, 90)));
    }

    [Theory]
    [InlineData(10, 10)]             // top-left
    [InlineData(790, 10)]            // top-right
    [InlineData(10, 590)]            // bottom-left
    [InlineData(790, 590)]           // bottom-right
    [InlineData(400, 8)]             // top edge
    [InlineData(400, 592)]           // bottom edge
    [InlineData(8, 300)]             // left edge
    [InlineData(792, 300)]           // right edge
    [InlineData(0, 0)]
    [InlineData(800, 600)]
    public void Stays_inside_the_viewport_at_every_edge_and_corner(double ax, double ay)
    {
        var (x, y) = HoverCardPlacement.Place(W, H, ax, ay, ViewW, ViewH);
        Assert.True(HoverCardPlacement.Fits(x, y, W, H, ViewW, ViewH), $"card at ({x},{y}) for cursor ({ax},{ay}) left the viewport");
        Assert.InRange(x, M, ViewW - W - M);
        Assert.InRange(y, M, ViewH - H - M);
    }

    [Fact]
    public void Pins_to_the_margin_when_the_card_is_larger_than_the_viewport()
    {
        var (x, y) = HoverCardPlacement.Place(1000, 800, 400, 300, 500, 400);
        Assert.Equal(M, x);
        Assert.Equal(M, y);
        Assert.False(HoverCardPlacement.Fits(x, y, 1000, 800, 500, 400));
    }

    [Fact]
    public void Skips_a_side_that_would_cover_the_marker_when_another_side_is_free()
    {
        // Cursor far enough from the left that below-left also fits; a marker sitting in the below-right
        // box should push the card to another free side.
        double ax = 400, ay = 200;
        var marker = new MapRect(ax + Gx + 10, ay + Gy + 10, 20, 20);
        var (x, y) = HoverCardPlacement.Place(W, H, ax, ay, ViewW, ViewH, avoid: marker);
        Assert.True(HoverCardPlacement.Fits(x, y, W, H, ViewW, ViewH));
        Assert.False(HoverCardPlacement.Overlaps(x, y, W, H, marker));
        // below-right would have overlapped; another candidate was chosen
        Assert.False(x == ax + Gx && y == ay + Gy);
    }

    [Fact]
    public void Still_places_on_screen_if_every_side_would_cover_a_huge_avoid_rect()
    {
        var huge = new MapRect(0, 0, ViewW, ViewH);
        var (x, y) = HoverCardPlacement.Place(W, H, 200, 150, ViewW, ViewH, avoid: huge);
        Assert.True(HoverCardPlacement.Fits(x, y, W, H, ViewW, ViewH));
        // fallback is the clamped default (below-right)
        Assert.Equal(200 + Gx, x);
        Assert.Equal(150 + Gy, y);
    }

    [Fact]
    public void Overlaps_is_false_for_touching_edges_only_when_they_do_not_share_area()
    {
        var r = new MapRect(100, 100, 50, 50);
        Assert.True(HoverCardPlacement.Overlaps(100, 100, 50, 50, r));
        Assert.True(HoverCardPlacement.Overlaps(120, 120, 10, 10, r));
        Assert.False(HoverCardPlacement.Overlaps(150, 100, 20, 20, r)); // touching the right edge
        Assert.False(HoverCardPlacement.Overlaps(0, 0, 50, 50, r));
        Assert.False(HoverCardPlacement.Overlaps(0, 0, 0, 10, r));
    }

    [Fact]
    public void Custom_gap_and_margin_are_honoured()
    {
        var (x, y) = HoverCardPlacement.Place(100, 40, 30, 30, 400, 300, gapX: 8, gapY: 4, margin: 2);
        Assert.Equal(38, x);
        Assert.Equal(34, y);
    }
}
