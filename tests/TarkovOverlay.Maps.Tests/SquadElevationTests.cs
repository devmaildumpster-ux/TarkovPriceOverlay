using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Squad;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>Squadmate elevation / distance on the 2D map. Names are irrelevant here.</summary>
public class SquadElevationTests
{
    private static readonly Vec3 Me = new(100, 10, 100);

    [Fact]
    public void Above_When_More_Than_Three_Metres_Higher()
    {
        var i = SquadElevation.Compute(Me, new Vec3(103, 14.2, 104), true)!;
        Assert.Equal(SquadLevel.Above, i.Level);
        Assert.Equal(5, i.DistanceMeters, 6);
        Assert.Equal("▲ +4m", SquadElevation.LabelCue(i));
        Assert.Equal("5 m away · Above you (+4.2 m)", SquadElevation.TooltipLine(i));
    }

    [Fact]
    public void Below_When_More_Than_Three_Metres_Lower()
    {
        var i = SquadElevation.Compute(Me, new Vec3(100, 4.9, 100), true)!;
        Assert.Equal(SquadLevel.Below, i.Level);
        Assert.Equal("▼ -5m", SquadElevation.LabelCue(i));
        Assert.Contains("Below you (-5.1 m)", SquadElevation.TooltipLine(i));
    }

    [Theory]
    [InlineData(13.0)]
    [InlineData(7.0)]
    [InlineData(10.0)]
    public void Same_Floor_Within_Threshold_Has_No_Cue(double y)
    {
        var i = SquadElevation.Compute(Me, new Vec3(130, y, 140), true)!;
        Assert.Equal(SquadLevel.Same, i.Level);
        Assert.Equal("", SquadElevation.LabelCue(i));
        Assert.StartsWith("50 m away · Same floor", SquadElevation.TooltipLine(i));
    }

    [Fact]
    public void Threshold_Matches_Compass()
    {
        Assert.Equal(3.0, CompassSquad.FloorThresholdMeters);
        var i = SquadElevation.Compute(Me, new Vec3(100, 10 + 3.01, 100), true)!;
        Assert.Equal(SquadLevel.Above, i.Level);
    }

    [Fact]
    public void Missing_Height_Or_Own_Position_Gives_No_Arrow()
    {
        var noH = SquadElevation.Compute(Me, new Vec3(100, double.NaN, 110), false)!;
        Assert.Equal(SquadLevel.Unknown, noH.Level);
        Assert.Equal("", SquadElevation.LabelCue(noH));
        Assert.Equal("10 m away · height unknown", SquadElevation.TooltipLine(noH));
        Assert.Null(SquadElevation.Compute(null, new Vec3(100, 20, 110), true));
        Assert.Equal("", SquadElevation.LabelCue(null));
        Assert.Equal("", SquadElevation.TooltipLine(null));
    }
}
