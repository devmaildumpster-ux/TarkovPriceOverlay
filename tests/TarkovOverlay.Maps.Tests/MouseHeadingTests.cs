using TarkovOverlay.Maps.Compass;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class MouseHeadingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static MouseHeadingTracker Anchored(double yaw, double dpc = 0.05)
    {
        var t = new MouseHeadingTracker { DegreesPerCount = dpc };
        t.Snap(yaw, "customs", T0);
        return t;
    }

    [Fact]
    public void Right_movement_increases_heading_left_decreases()
    {
        var t = Anchored(100);
        Assert.True(t.OnMouseDelta(200, true));
        Assert.Equal(110, t.Heading, 9);
        t.OnMouseDelta(-400, true);
        Assert.Equal(90, t.Heading, 9);
    }

    [Fact]
    public void Invert_flips_direction()
    {
        var t = Anchored(100);
        t.Invert = true;
        t.OnMouseDelta(200, true);
        Assert.Equal(90, t.Heading, 9);
        Assert.Equal(-200, t.CountsSinceAnchor);
    }

    [Theory]
    [InlineData(350, 400, 10)]    // wrap past 360
    [InlineData(5, -400, 345)]    // wrap below 0
    [InlineData(0, 7200 * 2, 0)]  // full turns
    [InlineData(10, -7200 * 3 - 400, 350)]
    public void Heading_wraps_0_to_360(double start, int dx, double expected)
    {
        var t = Anchored(start);
        t.OnMouseDelta(dx, true);
        Assert.Equal(expected, t.Heading, 6);
        Assert.InRange(t.Heading, 0, 359.999999);
    }

    [Fact]
    public void Gate_closed_never_moves_heading_and_marks_interval_unclean()
    {
        var t = Anchored(100);
        Assert.False(t.OnMouseDelta(300, false)); // inventory / menu / alt-tab
        Assert.Equal(100, t.Heading, 9);
        Assert.False(t.CleanSinceAnchor);
        Assert.Equal(0, t.CountsSinceAnchor);
    }

    [Fact]
    public void Zero_delta_changes_nothing()
    {
        var t = Anchored(100);
        Assert.False(t.OnMouseDelta(0, false));
        Assert.True(t.CleanSinceAnchor);
    }

    [Fact]
    public void No_movement_before_first_screenshot()
    {
        var t = new MouseHeadingTracker();
        Assert.False(t.OnMouseDelta(100, true));
    }

    [Fact]
    public void Screenshot_snaps_back_to_exact_heading_and_resets_interval()
    {
        var t = Anchored(100);
        t.OnMouseDelta(1000, true);
        Assert.Equal(150, t.Heading, 9);
        var iv = t.Snap(147.5, "customs", T0.AddSeconds(20));
        Assert.Equal(147.5, t.Heading, 9);
        Assert.True(iv.HadAnchor);
        Assert.Equal(100, iv.AnchorYaw, 9);
        Assert.Equal(147.5, iv.NewYaw, 9);
        Assert.Equal(1000, iv.Counts);
        Assert.True(iv.Clean);
        Assert.Equal(TimeSpan.FromSeconds(20), iv.Elapsed);
        Assert.Equal(0, t.CountsSinceAnchor);
        Assert.True(t.CleanSinceAnchor);
    }

    [Fact]
    public void First_screenshot_interval_has_no_anchor()
    {
        var t = new MouseHeadingTracker();
        Assert.False(t.Snap(10, "customs", T0).HadAnchor);
    }

    [Fact]
    public void Reset_forgets_anchor()
    {
        var t = Anchored(10);
        t.Reset();
        Assert.False(t.OnMouseDelta(50, true));
        Assert.False(t.Snap(20, "customs", T0).HadAnchor);
    }

    [Theory]
    [InlineData(0, 0.05)]
    [InlineData(-1, 0.05)]
    [InlineData(double.NaN, 0.05)]
    [InlineData(100, 1.0)]
    [InlineData(0.00001, 0.002)]
    public void Degrees_per_count_is_clamped(double v, double expected)
    {
        var t = new MouseHeadingTracker { DegreesPerCount = v };
        Assert.Equal(expected, t.DegreesPerCount, 9);
    }

    // ---- calibration ----

    private static CalibrationInterval Iv(double from, double to, long counts, bool clean = true, string? a = "customs", string? b = "customs", double secs = 20, bool had = true) =>
        new(had, from, to, counts, clean, a, b, TimeSpan.FromSeconds(secs));

    [Fact]
    public void Signed_turn_is_shortest_path()
    {
        Assert.Equal(20, MouseCalibration.SignedTurn(350, 10), 9);
        Assert.Equal(-20, MouseCalibration.SignedTurn(10, 350), 9);
        Assert.Equal(90, MouseCalibration.SignedTurn(0, 90), 9);
    }

    [Fact]
    public void Two_consistent_samples_establish_calibration()
    {
        var c = new MouseCalibration(false);
        Assert.Equal(0.04, c.Offer(Iv(0, 40, 1000), 0.05)!.Value, 9); // first sample applied
        var second = c.Offer(Iv(40, 0, -1100), 0.04);                  // left turn, negative counts: 0.03636
        Assert.NotNull(second);
        Assert.True(c.Established);
        Assert.InRange(second!.Value, 0.036, 0.0401);
    }

    [Fact]
    public void Established_calibration_blends_gently()
    {
        var c = new MouseCalibration(true);
        var v = c.Offer(Iv(0, 60, 1000), 0.05); // sample 0.06
        Assert.Equal(0.05 + 0.01 * MouseCalibration.Blend, v!.Value, 9);
    }

    [Fact]
    public void Outliers_are_rejected_when_established()
    {
        var c = new MouseCalibration(true);
        Assert.Null(c.Offer(Iv(0, 120, 1000), 0.05)); // 0.12, e.g. ADS or missed counts
        Assert.Equal("outlier", c.LastReason);
        Assert.Null(c.Offer(Iv(0, 20, 1000), 0.05));  // 0.02
    }

    [Theory]
    [InlineData(false, true, "customs", "customs", 20, 1000, 40, "first screenshot")]
    [InlineData(true, false, "customs", "customs", 20, 1000, 40, "cursor was visible or Tarkov not in front")]
    [InlineData(true, true, "customs", "woods", 20, 1000, 40, "map changed")]
    [InlineData(true, true, "customs", "customs", 600, 1000, 40, "screenshots too far apart")]
    [InlineData(true, true, "customs", "customs", 20, 50, 40, "too little mouse movement")]
    [InlineData(true, true, "customs", "customs", 20, 1000, 5, "turn too small")]
    [InlineData(true, true, "customs", "customs", 20, 1000, 175, "turn too large")]
    [InlineData(true, true, "customs", "customs", 20, -1000, 40, "mouse and turn directions disagree")]
    public void Bad_intervals_are_rejected(bool had, bool clean, string a, string b, double secs, long counts, double turn, string why)
    {
        var c = new MouseCalibration(true);
        Assert.Null(c.Offer(Iv(0, turn, counts, clean, a, b, secs, had), 0.05));
        Assert.Equal(why, c.LastReason);
    }

    [Fact]
    public void Calibration_uses_wraparound_turn()
    {
        var c = new MouseCalibration(true);
        var v = c.Offer(Iv(350, 30, 800), 0.05); // +40° over the wrap → 0.05
        Assert.Equal(0.05, v!.Value, 9);
    }

    [Fact]
    public void End_to_end_tracker_learns_true_sensitivity()
    {
        const double truth = 0.035;
        var t = new MouseHeadingTracker { DegreesPerCount = 0.05 };
        var c = new MouseCalibration(false);
        double s = 0.05, yaw = 10;
        t.Snap(yaw, "customs", T0);
        int[] moves = { 1500, -1200, 900, 2000, -700 };
        double time = 0;
        foreach (var m in moves)
        {
            t.OnMouseDelta(m, true);
            yaw = ((yaw + m * truth) % 360 + 360) % 360;
            time += 15;
            var iv = t.Snap(yaw, "customs", T0.AddSeconds(time));
            if (c.Offer(iv, s) is { } n) { s = n; t.DegreesPerCount = n; }
        }
        Assert.True(c.Established);
        Assert.Equal(truth, s, 4);
        // after calibration the live heading follows the true turn
        t.OnMouseDelta(1000, true);
        Assert.Equal(((yaw + 1000 * truth) % 360 + 360) % 360, t.Heading, 3);
    }

    [Fact]
    public void Menu_movement_between_screenshots_does_not_corrupt_calibration()
    {
        var t = Anchored(10);
        t.OnMouseDelta(1000, true);
        t.OnMouseDelta(5000, false); // moved the cursor in the inventory
        var iv = t.Snap(45, "customs", T0.AddSeconds(10));
        var c = new MouseCalibration(true);
        Assert.Null(c.Offer(iv, 0.05));
    }

    // ---- compass north compatibility (1.8.0) ----

    [Fact]
    public void Mouse_heading_keeps_map_north_offset()
    {
        var t = Anchored(0, 0.1);
        t.OnMouseDelta(900, true); // world yaw 90
        Assert.Equal(90, t.Heading, 9);
        Assert.Equal(270, CompassMath.MapHeading(t.Heading, 180), 9); // 180° maps: N is world south
        Assert.Equal(90, CompassMath.MapHeading(t.Heading, 0), 9);
    }
}
