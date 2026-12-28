using TarkovOverlay.Maps.Compass;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class CursorLockGateTests
{
    private const int Cx = 960, Cy = 540;

    private static bool Wide(CursorLockGate g, int x, int y, long t, bool showing = false) =>
        g.Update(showing, x, y, true, 1920, 1080, true, 0, 0, 1920, 1080, t);

    private static bool Pinned(CursorLockGate g, long t, bool showing = false) =>
        g.Update(showing, Cx, Cy, true, 1, 1, true, 0, 0, 1920, 1080, t);

    [Fact]
    public void Visible_cursor_closes_the_gate()
    {
        var g = new CursorLockGate();
        Assert.True(Wide(g, Cx, Cy, 0));
        Assert.False(Wide(g, Cx, Cy, 10, showing: true));
        Assert.False(g.IsOpen);
    }

    [Fact]
    public void Visible_cursor_closes_even_with_a_tight_clip()
    {
        var g = new CursorLockGate();
        Assert.True(Pinned(g, 0));
        Assert.False(Pinned(g, 10, showing: true));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 4)]
    public void Hidden_cursor_with_tiny_clip_is_open(int w, int h)
    {
        var g = new CursorLockGate();
        Assert.True(g.Update(false, Cx, Cy, true, w, h, true, 0, 0, 1920, 1080, 0));
        Assert.True(g.Update(false, Cx, Cy, true, w, h, true, 0, 0, 1920, 1080, 16));
    }

    [Fact]
    public void Hidden_cursor_pinned_at_window_center_with_full_screen_clip_is_open()
    {
        var g = new CursorLockGate();
        for (int i = 0; i < 20; i++) Assert.True(Wide(g, Cx, Cy, i * 8));
        Assert.True(Wide(g, Cx + 1, Cy - 1, 200));
        Assert.True(Wide(g, Cx, Cy, 208));
    }

    [Fact]
    public void Works_without_a_clip_rect_when_cursor_is_centered()
    {
        var g = new CursorLockGate();
        Assert.True(g.Update(false, Cx, Cy, false, 0, 0, true, 0, 0, 1920, 1080, 0));
        Assert.False(g.Update(false, 200, 200, false, 0, 0, true, 0, 0, 1920, 1080, 10));
    }

    [Fact]
    public void Inventory_movement_stays_closed_even_when_sweeping_across_center()
    {
        var g = new CursorLockGate();
        Assert.True(Wide(g, Cx, Cy, 0));

        Assert.False(Wide(g, 300, 200, 10));
        Assert.False(Wide(g, 1400, 800, 20));
        Assert.False(Wide(g, Cx - 12, Cy, 30));
        Assert.False(Wide(g, Cx, Cy, 40));
        Assert.False(Wide(g, Cx + 12, Cy, 50));
        Assert.False(Wide(g, 1600, 900, 60));
    }

    [Fact]
    public void Sweep_across_center_after_a_long_inventory_pause_does_not_open()
    {
        var g = new CursorLockGate();
        Assert.False(Wide(g, 200, 200, 0));
        Assert.False(Wide(g, Cx, Cy, 2000));
        Assert.False(Wide(g, Cx + 20, Cy + 5, 2010));
    }

    [Fact]
    public void Slow_inventory_sweep_through_center_stays_closed_during_cooldown()
    {
        var g = new CursorLockGate();
        Assert.False(Wide(g, Cx - 30, Cy, 0));
        long t = 0;
        for (int x = Cx - 28; x <= Cx + 28; x += 2)
        {
            t += 5;
            Assert.False(Wide(g, x, Cy, t));
        }
    }

    [Theory]
    [InlineData(25, 0)]
    [InlineData(-25, 0)]
    [InlineData(0, 25)]
    [InlineData(0, -25)]
    [InlineData(3, 0)]
    [InlineData(0, -3)]
    public void Moving_away_from_center_closes_the_gate(int dx, int dy)
    {
        var g = new CursorLockGate();
        Assert.True(Wide(g, Cx, Cy, 0));
        Assert.False(Wide(g, Cx + dx, Cy + dy, 10));
    }

    [Fact]
    public void Gradual_drift_away_from_center_closes_the_gate()
    {
        var g = new CursorLockGate();
        Assert.True(Wide(g, Cx, Cy, 0));
        Assert.True(Wide(g, Cx + 1, Cy, 10));
        Assert.True(Wide(g, Cx + 2, Cy, 20));
        Assert.False(Wide(g, Cx + 3, Cy, 30));
    }

    [Fact]
    public void Tight_clip_reopens_immediately_after_inventory()
    {
        var g = new CursorLockGate();
        Assert.False(Wide(g, 100, 100, 0));
        Assert.True(Pinned(g, 10));
        Assert.True(Wide(g, Cx, Cy, 20));
    }

    [Fact]
    public void Recentered_stationary_cursor_reopens_after_cooldown()
    {
        var g = new CursorLockGate();
        Assert.True(Wide(g, Cx, Cy, 0));
        Assert.False(Wide(g, 400, 300, 100));

        Assert.False(Wide(g, Cx, Cy, 110));
        Assert.False(Wide(g, Cx, Cy, 200));
        Assert.False(Wide(g, Cx, Cy, 349));
        Assert.True(Wide(g, Cx, Cy, 350));
        Assert.True(Wide(g, Cx, Cy, 360));
    }

    [Theory]
    [InlineData(8, 0, true)]
    [InlineData(0, -8, true)]
    [InlineData(9, 0, false)]
    [InlineData(0, 9, false)]
    public void Reopening_requires_the_tight_center_tolerance(int dx, int dy, bool expected)
    {
        var g = new CursorLockGate();
        Assert.False(Wide(g, 100, 100, 0));
        Assert.False(Wide(g, Cx + dx, Cy + dy, 10));
        Assert.Equal(expected, Wide(g, Cx + dx, Cy + dy, 300));
    }

    [Fact]
    public void Each_inventory_movement_restarts_the_cooldown()
    {
        var g = new CursorLockGate();
        Assert.False(Wide(g, 100, 100, 0));
        Assert.False(Wide(g, 200, 100, 200));
        Assert.False(Wide(g, Cx, Cy, 300));
        Assert.False(Wide(g, Cx, Cy, 449));
        Assert.True(Wide(g, Cx, Cy, 450));
    }

    [Fact]
    public void Visible_cursor_starts_the_cooldown()
    {
        var g = new CursorLockGate();
        Assert.False(Wide(g, Cx, Cy, 0, showing: true));
        Assert.False(Wide(g, Cx, Cy, 249));
        Assert.True(Wide(g, Cx, Cy, 250));
    }

    [Fact]
    public void Uses_the_center_of_a_window_on_a_secondary_monitor()
    {
        var g = new CursorLockGate();
        // Monitor to the left of the primary one, with negative coordinates.
        Assert.True(g.Update(false, -960, 540, true, 3840, 1080, true, -1920, 0, 0, 1080, 0));
        Assert.True(g.Update(false, -960, 540, true, 3840, 1080, true, -1920, 0, 0, 1080, 10));
        Assert.False(g.Update(false, 960, 540, true, 3840, 1080, true, -1920, 0, 0, 1080, 20));
    }

    [Fact]
    public void Missing_window_rect_closes_unless_the_cursor_is_tightly_clipped()
    {
        var g = new CursorLockGate();
        Assert.False(g.Update(false, Cx, Cy, true, 1920, 1080, false, 0, 0, 0, 0, 0));
        Assert.True(g.Update(false, Cx, Cy, true, 1, 1, false, 0, 0, 0, 0, 10));
    }

    [Fact]
    public void Clip_that_is_only_narrow_in_one_dimension_is_not_a_pinned_cursor()
    {
        var g = new CursorLockGate();
        Assert.False(g.Update(false, 100, 100, true, 1, 1080, true, 0, 0, 1920, 1080, 0));
    }

    [Fact]
    public void Reset_clears_previous_position_and_cooldown()
    {
        var g = new CursorLockGate();
        Assert.False(Wide(g, 100, 100, 0));
        g.Reset();
        Assert.False(g.IsOpen);
        Assert.True(Wide(g, Cx, Cy, 10));
        g.Reset();
        Assert.False(g.IsOpen);
        Assert.False(Wide(g, 100, 100, 20));
    }

    [Fact]
    public void Mark_unlocked_closes_until_cursor_is_stable_at_center()
    {
        var g = new CursorLockGate();
        Assert.True(Wide(g, Cx, Cy, 0));
        g.MarkUnlocked(10);
        Assert.False(g.IsOpen);
        Assert.False(Wide(g, Cx, Cy, 20));
        Assert.False(Wide(g, Cx, Cy, 259));
        Assert.True(Wide(g, Cx, Cy, 260));
    }
}
