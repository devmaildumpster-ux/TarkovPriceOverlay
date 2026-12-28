using Xunit;

using System.Text.Json;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Local;

namespace TarkovOverlay.Maps.Tests;

/// <summary>Playable border outlines: embedded data, map-name lookup, projection through a local registration, malformed input.</summary>
public class MapBordersTests
{
    private static readonly string[] ClassicMaps =
        { "customs", "factory", "groundzero", "interchange", "labs", "lighthouse", "reserve", "shoreline", "streets", "woods" };

    [Fact]
    public void EmbeddedBordersLoadForAllTenClassicMaps()
    {
        using var s = typeof(MapBorders).Assembly.GetManifestResourceStream(MapBorders.ResourceName);
        Assert.NotNull(s);
        Assert.Equal(ClassicMaps.OrderBy(x => x), MapBorders.Maps.OrderBy(x => x));
        foreach (var map in ClassicMaps)
        {
            var shapes = MapBorders.ForMap(map);
            Assert.NotEmpty(shapes);
            Assert.All(shapes, shape =>
            {
                Assert.True(shape.Count >= 3);
                Assert.All(shape, p => { Assert.True(double.IsFinite(p.X)); Assert.True(double.IsFinite(p.Z)); });
            });
        }
    }

    [Theory]
    [InlineData("shoreline", "shoreline")]
    [InlineData("Shoreline", "shoreline")]
    [InlineData("the-lab", "labs")]
    [InlineData("laboratory", "labs")]
    [InlineData("ground-zero", "groundzero")]
    [InlineData("sandbox", "groundzero")]
    [InlineData("streets-of-tarkov", "streets")]
    [InlineData("factory4_night", "factory")]
    [InlineData("night-factory", "factory")]
    public void AliasesResolveToTheSameOutlines(string alias, string canonical)
    {
        var expected = MapBorders.ForMap(canonical);
        var actual = MapBorders.ForMap(alias);
        Assert.NotEmpty(expected);
        Assert.Same(expected, actual);
    }

    [Theory]
    [InlineData("end-of-the-line")]
    [InlineData("endoftheline")]
    [InlineData("terminal")]
    [InlineData("not-a-map")]
    [InlineData("")]
    [InlineData(null)]
    public void MapsWithoutOutlinesReturnEmpty(string? map)
    {
        Assert.Empty(MapBorders.ForMap(map));
        var reg = new LocalMapRegistration("shoreline", 8192, 8192, -1000, 1120, -300, 1820);
        Assert.Empty(MapBorders.Project(map, new MapTransform(reg.Transform, 0)));
    }

    [Fact]
    public void ProjectionMatchesLocalRegistrationPixels()
    {
        var reg = new LocalMapRegistration("shoreline", 8192, 8192, -1000, 1120, -300, 1820);
        var projected = MapBorders.Project("shoreline", new MapTransform(reg.Transform, 0));
        var world = MapBorders.ForMap("shoreline");
        Assert.Equal(world.Count, projected.Count);
        for (int i = 0; i < world.Count; i++)
        {
            Assert.Equal(world[i].Count, projected[i].Count);
            for (int j = 0; j < world[i].Count; j++)
            {
                var px = reg.ToPixel(world[i][j].X, world[i][j].Z);
                Assert.Equal(px.X * reg.Unit, projected[i][j].X, 6);
                Assert.Equal(px.Y * reg.Unit, projected[i][j].Y, 6);
            }
        }
        // West (+X) maps to the left, north (-Z) to the top.
        var a = new MapTransform(reg.Transform, 0);
        Assert.True(a.ToMap(100, 0).X < a.ToMap(-100, 0).X);
        Assert.True(a.ToMap(0, -100).Y < a.ToMap(0, 100).Y);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"maps\": []}")]
    [InlineData("{\"maps\": {\"atlantis\": []}}")]
    [InlineData("{\"maps\": {\"woods\": {}}}")]
    [InlineData("{\"maps\": {\"woods\": [[0, 0]]}}")]
    [InlineData("{\"maps\": {\"woods\": [[[0, 0], [1], [2, 2]]]}}")]
    [InlineData("{\"maps\": {\"woods\": [[[0, 0], [1, \"x\"], [2, 2]]]}}")]
    [InlineData("{\"maps\": {\"woods\": [[[0, 0], [1, 1e999], [2, 2]]]}}")]
    public void MalformedBorderDataIsRejected(string json)
    {
        Assert.ThrowsAny<Exception>(() => MapBorders.Parse(json));
    }

    [Fact]
    public void ValidBorderDataIsParsedAndShortShapesDropped()
    {
        var parsed = MapBorders.Parse("{\"maps\": {\"woods\": [[[0, 0], [10, 0], [10, 10]], [[1, 1], [2, 2]]]}}");
        var shapes = Assert.Single(parsed).Value;
        Assert.Equal("woods", Assert.Single(parsed).Key);
        Assert.Equal(3, Assert.Single(shapes).Count);
        Assert.Equal((10.0, 10.0), shapes[0][2]);
    }
}
