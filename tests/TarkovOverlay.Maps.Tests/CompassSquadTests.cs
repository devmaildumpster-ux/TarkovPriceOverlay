using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Squad;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>1.8.0: squadmate pips on the FPS compass (bearing, floor arrows, staleness). Names are fake.</summary>
public class CompassSquadTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static SquadMarker M(string id, double x, double y, double z, TimeSpan age = default) =>
        new(id, "mate" + id, "customs", new Vec3(x, y, z), 0, Now - age);

    [Theory]
    [InlineData(0, 10, 0)]     // +Z
    [InlineData(10, 0, 90)]    // +X
    [InlineData(0, -10, 180)]
    [InlineData(-10, 0, 270)]
    [InlineData(10, 10, 45)]
    public void Bearing_is_world_yaw_from_us_to_them(double dx, double dz, double expected)
    {
        var me = new Vec3(81.21, 8.77, -258.51); // the example filename position
        var pip = Assert.Single(CompassSquad.Pips(me, new[] { M("1", me.X + dx, me.Y, me.Z + dz) }, Now));
        Assert.Equal(expected, pip.WorldYaw, 6);
        Assert.Equal(Math.Sqrt(dx * dx + dz * dz), pip.DistanceMeters, 6);
    }

    [Fact]
    public void Customs_mate_drawn_above_us_on_the_map_is_dead_ahead_when_facing_map_north()
    {
        var customs = MapDataService.LoadFallbackDefinitions().Single(d => d.Key == "customs");
        var north = CompassMath.MapNorthYaw(customs.Projection); // 180 on Customs
        var me = new Vec3(100, 0, 50);
        var pip = Assert.Single(CompassSquad.Pips(me, new[] { M("1", 100, 0, 30) }, Now)); // −Z = up on Customs
        Assert.Equal(0, CompassMath.MapHeading(pip.WorldYaw, north), 6); // compass "N"
        Assert.Equal(0, CompassMath.RelativeBearing(CompassMath.MapHeading(180, north), CompassMath.MapHeading(pip.WorldYaw, north)), 6);
        // world yaw 90 on Customs = facing map-west (270): the mate (map north) is 90° to our right
        Assert.Equal(270, CompassMath.MapHeading(90, north), 6);
        Assert.Equal(90, CompassMath.RelativeBearing(CompassMath.MapHeading(90, north), CompassMath.MapHeading(pip.WorldYaw, north)), 6);
    }

    [Theory]
    [InlineData(8.77, 8.77, SquadLevel.Same)]
    [InlineData(8.77, 11.77, SquadLevel.Same)]    // exactly the threshold is still "same floor"
    [InlineData(8.77, 11.78, SquadLevel.Above)]
    [InlineData(8.77, 5.77, SquadLevel.Same)]
    [InlineData(8.77, 5.0, SquadLevel.Below)]
    [InlineData(-2, 20, SquadLevel.Above)]
    [InlineData(8.77, double.NaN, SquadLevel.Unknown)] // host sent no height → no arrow
    public void Floor_arrow(double myY, double theirY, SquadLevel expected) => Assert.Equal(expected, CompassSquad.Level(myY, theirY));

    [Fact]
    public void Threshold_is_three_metres() => Assert.Equal(3.0, CompassSquad.FloorThresholdMeters);

    [Fact]
    public void Missing_height_still_gives_a_pip_without_arrow()
    {
        var me = new Vec3(0, 8.77, 0);
        var pip = Assert.Single(CompassSquad.Pips(me, new[] { M("1", 0, double.NaN, 20) }, Now));
        Assert.Equal(SquadLevel.Unknown, pip.Level);
        Assert.True(double.IsNaN(pip.HeightDelta));
        Assert.Equal(0, pip.WorldYaw);
    }

    [Fact]
    public void Height_delta_and_order_nearest_first()
    {
        var me = new Vec3(0, 8.77, 0);
        var pips = CompassSquad.Pips(me, new[] { M("far", 0, 20, 100), M("near", 5, 0, 0) }, Now);
        Assert.Equal(new[] { "near", "far" }, pips.Select(p => p.Id));
        Assert.Equal(SquadLevel.Below, pips[0].Level);
        Assert.Equal(-8.77, pips[0].HeightDelta, 6);
        Assert.Equal(SquadLevel.Above, pips[1].Level);
    }

    [Fact]
    public void Stale_pips_fade_and_old_ones_hide()
    {
        var me = new Vec3(0, 0, 0);
        var pips = CompassSquad.Pips(me, new[]
        {
            M("fresh", 1, 0, 1, TimeSpan.FromSeconds(20)),
            M("stale", 2, 0, 2, TimeSpan.FromMinutes(3)),
            M("gone", 3, 0, 3, CompassSquad.HideAfter + TimeSpan.FromSeconds(1)),
        }, Now);
        Assert.Equal(new[] { "fresh", "stale" }, pips.Select(p => p.Id));
        Assert.False(pips[0].Stale);
        Assert.True(pips[1].Stale);
    }

    [Fact]
    public void Snapshot_without_height_parses_and_reaches_the_compass()
    {
        var msg = Assert.IsType<SquadSnapshotMessage>(SquadWire.Parse("""
            {"type":"snapshot","version":1,"snapshot":{"sentAt":"2026-12-10T12:00:00Z","members":[
              {"id":"1","name":"A","position":{"scene":"maps/customs_preset.bundle","mode":"pve","x":1,"z":3,"yaw":0,"capturedAt":"2026-12-10T12:00:00Z"},"receivedAt":"2026-12-10T12:00:00Z"}]}}
            """));
        var marks = SquadRoster.Markers(msg.Snapshot, null, m => m == "customs", "pve", Now);
        var m = Assert.Single(marks);
        Assert.False(m.HasHeight);
        Assert.Equal(SquadLevel.Unknown, Assert.Single(CompassSquad.Pips(new Vec3(0, 1, 0), marks, Now)).Level);
    }

    [Fact]
    public void Only_markers_given_are_used_map_filtering_happens_in_the_roster()
    {
        var snap = new SquadSnapshot(new[]
        {
            new SquadMember("1", "A", new SquadPosition("maps/customs_preset.bundle", "pve", 1, 0, 1, 0, Now), Now),
            new SquadMember("2", "B", new SquadPosition("maps/woods_preset.bundle", "pve", 1, 0, 1, 0, Now), Now),
        }, Now);
        var onCustoms = SquadRoster.Markers(snap, null, m => m == "customs", "pve", Now);
        Assert.Equal("A", Assert.Single(CompassSquad.Pips(new Vec3(0, 0, 0), onCustoms, Now)).Name);
    }
}
