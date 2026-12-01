using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Geometry;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>
/// World-axis bearings: Unity / Tarkov yaw 0 faces +Z (North), 90 faces +X (East). Relative 0 means the player is
/// looking straight at the target, +90 is to their right, −90 to their left, ±180 is behind.
/// </summary>
public class CompassMathTests
{
    [Fact]
    public void World_yaw_follows_Tarkov_axes()
    {
        Assert.Equal(0, CompassMath.WorldYaw(0, 0, 0, 10), 6);     // +Z = North
        Assert.Equal(90, CompassMath.WorldYaw(0, 0, 10, 0), 6);    // +X = East
        Assert.Equal(180, CompassMath.WorldYaw(0, 0, 0, -10), 6);  // −Z = South
        Assert.Equal(270, CompassMath.WorldYaw(0, 0, -10, 0), 6);  // −X = West
        Assert.Equal(45, CompassMath.WorldYaw(0, 0, 10, 10), 6);   // NE
    }

    [Theory]
    [InlineData(0, 0, 100, 0, 90)]     // standing at origin, looking east at a target on +X
    [InlineData(50, 20, 50, 120, 0)]   // due north of the player
    [InlineData(0, 0, -30, 0, 270)]
    public void World_yaw_from_player_to_target(double px, double pz, double tx, double tz, double expected) =>
        Assert.Equal(expected, CompassMath.WorldYaw(px, pz, tx, tz), 6);

    [Fact]
    public void Facing_the_target_is_dead_ahead()
    {
        var player = new Vec3(100, 0, 200);
        var target = new Vec3(100 + 40, 0, 200 + 80); // some NE-ish offset
        var yaw = CompassMath.WorldYaw(player, target);
        Assert.Equal(0, CompassMath.RelativeBearing(yaw, yaw), 9);
        Assert.Equal(0, CompassMath.RelativeBearing(yaw, CompassMath.WorldYaw(player, target)), 9);
    }

    [Fact]
    public void Target_90_degrees_right_is_positive()
    {
        // Face North (0°); target is due East.
        Assert.Equal(90, CompassMath.RelativeBearing(0, 90), 9);
        // Face East; target is due South.
        Assert.Equal(90, CompassMath.RelativeBearing(90, 180), 9);
        // Face 350° (almost North); target at 80° is still 90° to the right.
        Assert.Equal(90, CompassMath.RelativeBearing(350, 80), 9);
    }

    [Fact]
    public void Target_90_degrees_left_is_negative()
    {
        Assert.Equal(-90, CompassMath.RelativeBearing(0, 270), 9);
        Assert.Equal(-90, CompassMath.RelativeBearing(90, 0), 9);
        Assert.Equal(-90, CompassMath.RelativeBearing(10, 280), 9);
    }

    [Fact]
    public void Directly_behind_is_plus_or_minus_180_and_clamps_to_the_tape_edge()
    {
        Assert.Equal(180, CompassMath.RelativeBearing(0, 180), 9);
        Assert.Equal(180, CompassMath.RelativeBearing(90, 270), 9);
        // −180 input yaw difference normalizes to +180.
        Assert.Equal(180, CompassMath.RelativeBearing(0, -180), 9);

        var (placed, off, edge) = CompassMath.PlaceOnTape(180);
        Assert.True(off);
        Assert.Equal(1, edge);
        Assert.Equal(60, placed, 9); // right edge of a 120° tape

        (placed, off, edge) = CompassMath.PlaceOnTape(-170);
        Assert.True(off);
        Assert.Equal(-1, edge);
        Assert.Equal(-60, placed, 9);
    }

    [Fact]
    public void Relative_bearing_wraps_across_0_and_360()
    {
        Assert.Equal(20, CompassMath.RelativeBearing(350, 10), 9);
        Assert.Equal(-20, CompassMath.RelativeBearing(10, 350), 9);
        Assert.Equal(1, CompassMath.RelativeBearing(359.5, 0.5), 6);
        Assert.Equal(0, CompassMath.RelativeBearing(0, 360), 9);
        Assert.Equal(0, CompassMath.RelativeBearing(360, 0), 9);
    }

    [Fact]
    public void On_tape_fraction_is_center_left_right()
    {
        Assert.Equal(0.5, CompassMath.TapeFraction(0), 9);
        Assert.Equal(0, CompassMath.TapeFraction(-60), 9);
        Assert.Equal(1, CompassMath.TapeFraction(60), 9);
        var (placed, off, _) = CompassMath.PlaceOnTape(15);
        Assert.False(off);
        Assert.Equal(0.5 + 15 / 120.0, CompassMath.TapeFraction(placed), 9);
    }

    [Fact]
    public void Horizontal_distance_ignores_height()
    {
        Assert.Equal(50, CompassMath.HorizontalDistance(new Vec3(0, 99, 0), new Vec3(30, 0, 40)), 9);
        Assert.Equal(0, CompassMath.HorizontalDistance(new Vec3(1, 5, 2), new Vec3(1, 50, 2)), 9);
    }

    [Fact]
    public void Horizontal_fov_from_vertical_fov_and_aspect()
    {
        // 63° vertical at 16:9: h = 2 atan(tan(31.5°) × 16/9) ≈ 94.90°.
        var h = CompassMath.HorizontalFov(63, 16.0 / 9.0);
        Assert.InRange(h, 94.7, 95.1);
        Assert.Equal(0, CompassMath.HorizontalFov(63, 0));
        // Square window: hFov = vFov.
        Assert.Equal(63, CompassMath.HorizontalFov(63, 1), 6);
    }

    [Fact]
    public void Yaw_delta_sign_world_shifts_left_when_player_turns_right()
    {
        // 256 px strip, 90° hFOV → 90/256 ° per pixel.
        Assert.Equal(90.0 / 256 * 10, CompassMath.YawDeltaFromShift(-10, 256, 90), 9);
        Assert.Equal(-90.0 / 256 * 10, CompassMath.YawDeltaFromShift(10, 256, 90), 9);
        Assert.Equal(0, CompassMath.YawDeltaFromShift(0, 256, 90), 9);
        Assert.Equal(0, CompassMath.YawDeltaFromShift(-5, 0, 90), 9);
    }

    [Fact]
    public void Formatters()
    {
        Assert.Equal("240m", CompassMath.FormatDistance(239.6));
        Assert.Equal("9.4m", CompassMath.FormatDistance(9.4));
        Assert.Equal("0°", CompassMath.FormatHeading(0));
        Assert.Equal("90°", CompassMath.FormatHeading(90.4));
        Assert.Equal("0°", CompassMath.FormatHeading(360));
    }

    [Fact]
    public void Cardinals_are_the_eight_world_headings()
    {
        Assert.Equal(new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" }, CompassMath.Cardinals.Select(c => c.Label));
        Assert.Equal(new[] { 0d, 45, 90, 135, 180, 225, 270, 315 }, CompassMath.Cardinals.Select(c => c.Yaw));
    }
}
