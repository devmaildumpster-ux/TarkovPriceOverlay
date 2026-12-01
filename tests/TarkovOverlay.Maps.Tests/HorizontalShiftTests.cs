using TarkovOverlay.Core.Detection;
using TarkovOverlay.Maps.Compass;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class HorizontalShiftTests
{
    private static RgbImage Strip(int width, int height, int barX, int barW = 18, byte bg = 36, byte fg = 210)
    {
        var img = new RgbImage(width, height);
        img.Fill(new PixelRect(0, 0, width, height), bg, bg, bg);
        int x = Math.Clamp(barX, 0, width - 1);
        int w = Math.Clamp(barW, 1, width - x);
        img.Fill(new PixelRect(x, 0, w, height), fg, fg, fg);
        return img;
    }

    private static ShiftResult Shift(RgbImage prev, RgbImage curr) =>
        HorizontalShift.Estimate(HorizontalShift.ColumnProfile(prev), HorizontalShift.ColumnProfile(curr));

    [Fact]
    public void Right_turn_shifts_the_world_left_and_increases_yaw()
    {
        // A bright bar moves 10 px left → features have Dx ≈ −10; player turned right.
        var prev = Strip(256, 32, barX: 90);
        var curr = Strip(256, 32, barX: 80);
        var r = Shift(prev, curr);
        Assert.True(r.Accepted, $"rejected: conf={r.Confidence:0.00} contrast={r.Contrast:0.0} dx={r.Dx:0.00}");
        Assert.InRange(r.Dx, -11.2, -8.8);
        var dYaw = CompassMath.YawDeltaFromShift(r.Dx, 256, 90);
        Assert.True(dYaw > 0, $"expected +yaw (right turn), got {dYaw}");
        Assert.InRange(dYaw, 8.8 * 90 / 256, 11.2 * 90 / 256);
    }

    [Fact]
    public void Left_turn_shifts_the_world_right_and_decreases_yaw()
    {
        var prev = Strip(256, 32, barX: 80);
        var curr = Strip(256, 32, barX: 95);
        var r = Shift(prev, curr);
        Assert.True(r.Accepted);
        Assert.InRange(r.Dx, 13.8, 16.2);
        Assert.True(CompassMath.YawDeltaFromShift(r.Dx, 256, 90) < 0);
    }

    [Fact]
    public void Zero_motion_is_accepted_near_zero()
    {
        var img = Strip(256, 32, barX: 100);
        var r = Shift(img, img);
        Assert.True(r.Accepted);
        Assert.InRange(r.Dx, -0.4, 0.4);
        Assert.Equal(0, CompassMath.YawDeltaFromShift(r.Dx, 256, 90), 2);
    }

    [Fact]
    public void Low_contrast_and_pure_noise_are_rejected()
    {
        var flat = new float[256];
        Array.Fill(flat, 40f);
        var r = HorizontalShift.Estimate(flat, flat);
        Assert.False(r.Accepted);
        Assert.True(r.Contrast < HorizontalShift.DefaultMinContrast);

        var almost = new RgbImage(256, 32);
        almost.Fill(new PixelRect(0, 0, 256, 32), 40, 40, 40);
        almost.Fill(new PixelRect(80, 0, 4, 32), 44, 44, 44); // tiny bump, low contrast
        var low = Shift(almost, almost);
        Assert.False(low.Accepted);

        var rng = new Random(7);
        var noiseA = new float[256];
        var noiseB = new float[256];
        for (int i = 0; i < 256; i++) { noiseA[i] = rng.Next(0, 256); noiseB[i] = rng.Next(0, 256); }
        var n = HorizontalShift.Estimate(noiseA, noiseB);
        Assert.False(n.Accepted);
    }

    [Fact]
    public void Fov_to_degrees_matches_the_horizontal_fov_formula()
    {
        var hFov = CompassMath.HorizontalFov(63, 1920.0 / 1080.0);
        // A 16 px leftward world shift on a 256 px strip:
        var dYaw = CompassMath.YawDeltaFromShift(-16, 256, hFov);
        Assert.Equal(16 * hFov / 256, dYaw, 9);
        Assert.InRange(dYaw, 5.85, 6.00); // 16/256 * ~94.90 ≈ 5.93
    }

    [Fact]
    public void Heading_tracker_snaps_and_accumulates_right_turns()
    {
        var t = new HeadingTracker();
        t.Snap(10);
        Assert.Equal(10, t.Heading, 9);

        var prev = Strip(256, 32, 90);
        Assert.False(t.TryAdvance(HorizontalShift.ColumnProfile(prev), 90, out _)); // first frame is the reference

        var curr = Strip(256, 32, 80); // 10 px left, +yaw
        Assert.True(t.TryAdvance(HorizontalShift.ColumnProfile(curr), 90, out var shift));
        Assert.True(shift.Accepted);
        Assert.InRange(t.Heading, 10 + 2.5, 10 + 4.5); // ~10 px × 90/256° with light delta smoothing

        t.Snap(180); // a new PrtScn resets drift
        Assert.Equal(180, t.Heading, 9);
    }

    [Fact]
    public void Heading_tracker_wraps_across_360()
    {
        var t = new HeadingTracker();
        t.Snap(358);
        var prev = Strip(256, 32, 90);
        t.TryAdvance(HorizontalShift.ColumnProfile(prev), 90, out _);
        var curr = Strip(256, 32, 70); // larger right turn, ~ +7°
        t.TryAdvance(HorizontalShift.ColumnProfile(curr), 90, out _);
        // 358 + ~7 wraps to a small positive heading.
        Assert.True(t.Heading < 20 || t.Heading > 350, $"heading {t.Heading}");
        if (t.Heading < 20) Assert.InRange(t.Heading, 0, 20);
    }

    [Fact]
    public void Column_profile_averages_rows()
    {
        var img = new RgbImage(4, 2);
        img.Set(0, 0, 0, 0, 0); img.Set(0, 1, 200, 0, 0);
        img.Set(1, 0, 100, 100, 100); img.Set(1, 1, 100, 100, 100);
        var p = HorizontalShift.ColumnProfile(img);
        Assert.Equal(4, p.Length);
        Assert.True(p[1] > p[0]); // mid-grey column brighter than the half-black one
        Assert.True(HorizontalShift.Contrast(p) > 0);
    }
}
