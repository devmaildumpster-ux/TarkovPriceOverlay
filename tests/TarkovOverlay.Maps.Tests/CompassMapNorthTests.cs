using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>
/// 1.8.0 regression: the FPS compass used world +Z as N, but tarkov.dev drawings are rotated (coordinateRotation),
/// so on 180° maps facing up on the map read "S" on the compass, and Factory / Labs were 90° off.
/// The compass now reads relative to each drawing's north; these tests pin it for every bundled map.
/// </summary>
public class CompassMapNorthTests
{
    public static IEnumerable<object[]> AllDrawings() =>
        MapDataService.LoadFallbackDefinitions().Select(d => new object[] { d.Key });

    private static MapDefinition Def(string key) => MapDataService.LoadFallbackDefinitions().Single(d => d.Key == key);

    [Theory]
    [InlineData("customs", 180)]
    [InlineData("woods", 180)]
    [InlineData("shoreline", 180)]
    [InlineData("interchange", 180)]
    [InlineData("reserve", 180)]
    [InlineData("lighthouse", 180)]
    [InlineData("streets-of-tarkov", 180)]
    [InlineData("ground-zero", 180)]
    [InlineData("terminal", 180)]
    [InlineData("icebreaker", 180)]
    [InlineData("factory", 90)]
    [InlineData("the-lab", 270)]
    [InlineData("the-labyrinth", 270)]
    public void Map_north_is_the_drawing_rotation(string key, double expectedNorthYaw)
    {
        var d = Def(key);
        Assert.Equal(expectedNorthYaw, d.CoordinateRotation, 6);
        Assert.Equal(expectedNorthYaw, CompassMath.MapNorthYaw(d.Projection), 6);
    }

    [Theory]
    [MemberData(nameof(AllDrawings))]
    public void Facing_up_on_the_map_reads_N_and_right_reads_E(string key)
    {
        var d = Def(key);
        var north = CompassMath.MapNorthYaw(d.Projection);
        var c = Centre(d);
        for (int screen = 0; screen < 360; screen += 45)
        {
            // find the world yaw whose map arrow points `screen` degrees clockwise from up, then read the compass
            double world = WorldYawForScreen(d, c, screen);
            Assert.Equal(screen, Wrap(d.Projection.ScreenHeading(c.X, c.Z, world)), 3);
            // Cardinals match on every map. Diagonals only on square-scaled drawings: Icebreaker's drawing is stretched
            // (x 2.0, z 3.5), so a 45° line on screen is not 45° in the world; the compass keeps true world angles.
            bool square = Math.Abs(d.Transform![0] - d.Transform[2]) < 1e-9;
            if (screen % 90 == 0 || square) Assert.Equal(screen, Wrap(CompassMath.MapHeading(world, north)), 1);
        }
    }

    [Theory]
    [MemberData(nameof(AllDrawings))]
    public void Turning_right_increases_the_heading_on_every_map(string key)
    {
        // no drawing is mirrored: +90° of world yaw is +90° clockwise on screen
        var d = Def(key);
        var c = Centre(d);
        var h0 = d.Projection.ScreenHeading(c.X, c.Z, 10);
        var h1 = d.Projection.ScreenHeading(c.X, c.Z, 100);
        Assert.InRange(Wrap(h1 - h0), 60, 120); // clockwise, never mirrored (Icebreaker is stretched, ~101°)
    }

    [Theory]
    [MemberData(nameof(AllDrawings))]
    public void Target_above_us_on_the_map_is_at_compass_N_and_bearing_follows_the_screen(string key)
    {
        var d = Def(key);
        var north = CompassMath.MapNorthYaw(d.Projection);
        var me = Centre(d);
        var pm = d.Projection.ToMap(me);
        // a target drawn straight above us, and one drawn to our right
        var up = d.Projection.ToGame(new MapPoint(pm.X, pm.Y - 20));
        var right = d.Projection.ToGame(new MapPoint(pm.X + 20, pm.Y));
        Assert.Equal(0, Wrap(CompassMath.MapHeading(CompassMath.WorldYaw(me.X, me.Z, up.X, up.Z), north)), 1);
        Assert.Equal(90, Wrap(CompassMath.MapHeading(CompassMath.WorldYaw(me.X, me.Z, right.X, right.Z), north)), 1);
        // facing up on the map: the target above is dead ahead, the one on the right is +90 (right side of the tape)
        double facingUp = WorldYawForScreen(d, me, 0);
        Assert.Equal(0, CompassMath.RelativeBearing(facingUp, CompassMath.WorldYaw(me.X, me.Z, up.X, up.Z)), 1);
        Assert.Equal(90, CompassMath.RelativeBearing(facingUp, CompassMath.WorldYaw(me.X, me.Z, right.X, right.Z)), 1);
    }

    [Fact]
    public void Customs_regression_from_report()
    {
        // On Customs (180°) facing world yaw 180 points UP on the map. The old compass showed 180 = "S".
        var d = Def("customs");
        Assert.Equal(0, d.Projection.ScreenHeading(0, 0, 180), 6);
        Assert.Equal(0, CompassMath.MapHeading(180, CompassMath.MapNorthYaw(d.Projection)), 6);
    }

    private static Vec3 Centre(MapDefinition d)
    {
        var r = d.BoundsRect;
        var (x, z) = d.Projection.ToGame(new MapPoint(r.X + r.Width / 2, r.Y + r.Height / 2));
        return new Vec3(x, 0, z);
    }

    private static double WorldYawForScreen(MapDefinition d, Vec3 c, double screenDeg)
    {
        var p = d.Projection.ToMap(c);
        var r = screenDeg * Math.PI / 180;
        var to = d.Projection.ToGame(new MapPoint(p.X + Math.Sin(r), p.Y - Math.Cos(r)));
        return CompassMath.WorldYaw(c.X, c.Z, to.X, to.Z);
    }

    private static double Wrap(double deg) { var v = MapTransform.Normalize(deg); return v > 359.5 ? v - 360 : v; }
}
