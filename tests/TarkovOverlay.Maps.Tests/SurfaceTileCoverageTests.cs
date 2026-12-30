using System.Text.Json.Nodes;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Local;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class SurfaceTileCoverageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tpo-coverage-" + Guid.NewGuid().ToString("N"));

    public SurfaceTileCoverageTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(Path.Combine(_dir, "overview.png"), new byte[] { 0 });
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // z0 and z1 are coarse (z1 = outer pass); z2 and z3 are detail levels.
    // Fine tile (0,0), (1,0), ... : remove only fine tile 3_3.
    // Its z2 parent 1_1 still exists, so z1 tile 0_0 has all four immediate children,
    // but it inherited a dark quadrant from the missing finest tile.
    private LocalTilePyramid Make(bool filled = false, int version = 5, string map = "lighthouse")
    {
        int[] sizes = { 4000, 8000, 16000, 32000 };
        var finest = new HashSet<(int C, int R)>();
        // Limit the outer part: only the first 2x2 tiles at z1 contain details.
        for (int c = 0; c < 16; c++)
            for (int r = 0; r < 8; r++)
                finest.Add((c, r));
        finest.Remove((3, 3));
        // Make z1 (1,0) miss an immediate child: the old generator rendered this outer tile directly.
        for (int c = 6; c < 8; c++)
            for (int r = 0; r < 2; r++)
                finest.Remove((c, r));

        var sets = new HashSet<(int C, int R)>[4];
        sets[3] = finest;
        for (int z = 2; z >= 0; z--)
            sets[z] = sets[z + 1].Select(t => (t.C / 2, t.R / 2)).ToHashSet();
        sets[1].Add((3, 3));
        sets[0].Add((1, 1));

        var levels = new JsonArray();
        for (int z = 0; z < 4; z++)
        {
            var tiles = new JsonArray();
            foreach (var t in sets[z]) tiles.Add((JsonNode?)$"{t.C}_{t.R}");
            int n = (sizes[z] + 511) / 512;
            levels.Add((JsonNode)new JsonObject { ["level"] = z, ["size"] = sizes[z], ["cols"] = n, ["rows"] = n, ["tiles"] = tiles });
        }
        var surface = new JsonObject { ["transparent"] = false, ["ext"] = "jpg", ["levels"] = levels };
        if (filled) { surface["outer_level"] = 1; surface["outer_fill_complete"] = true; }
        var doc = new JsonObject
        {
            ["format"] = "tarkov-overlay-tiles", ["version"] = 1, ["map"] = map, ["render_version"] = version,
            ["tile_size"] = 512,
            ["overview"] = new JsonObject { ["file"] = "overview.png", ["width"] = 2048, ["height"] = 2048 },
            ["layers"] = new JsonObject { ["surface"] = surface },
        };
        return LocalTilePyramid.Parse(doc.ToJsonString(), _dir, new LocalMapRegistration(map, 8192, 8192, -1000, 1120, -300, 1820));
    }

    [Fact]
    public void Existing_maps_hide_deep_holes_even_when_all_immediate_children_exist()
    {
        var p = Make();
        var s = p.Layer("surface")!;
        for (int c = 0; c < 2; c++)
            for (int r = 0; r < 2; r++)
                Assert.True(s.Levels[2].Has(c, r));

        var cov = Assert.IsType<SurfaceTileCoverage>(SurfaceTileCoverage.Create(p));
        Assert.True(s.Levels[1].Has(0, 0));
        Assert.False(cov.IsComplete(1, 0, 0));
        Assert.Equal(new MapRect(0.75, 0.75, 0.25, 0.25), Assert.Single(cov.Holes(1, 0, 0)));
        Assert.Equal(new MapRect(0.5, 0.5, 0.5, 0.5), Assert.Single(cov.Holes(2, 1, 1)));
        Assert.Equal(new MapRect(0.375, 0.375, 0.125, 0.125), Assert.Single(cov.Holes(0, 0, 0)));
        Assert.Empty(cov.Holes(3, 2, 2));

        // Both the missing finest tile and partial parents use the overview, never the black-filled parent.
        Assert.Null(cov.Fallback(3, 3, 3));
        Assert.Null(cov.Fallback(2, 1, 1));
        Assert.Null(cov.Fallback(1, 0, 0));
    }

    [Fact]
    public void Existing_maps_reuse_directly_rendered_coarse_outer_tiles()
    {
        var cov = SurfaceTileCoverage.Create(Make())!;
        Assert.True(cov.IsComplete(1, 1, 0));
        Assert.Empty(cov.Holes(1, 1, 0));
        foreach (var (z, c, r) in new[] { (2, 3, 0), (3, 6, 1), (3, 7, 1) })
        {
            var fb = cov.Fallback(z, c, r);
            Assert.NotNull(fb);
            Assert.Equal(1, fb!.Value.Level.Level);
            Assert.Equal((1, 0), (fb.Value.Col, fb.Value.Row));
        }
        var outer = cov.Fallback(3, 12, 12);
        Assert.NotNull(outer);
        Assert.Equal((1, 3, 3), (outer!.Value.Level.Level, outer.Value.Col, outer.Value.Row));
        Assert.Null(cov.Fallback(3, 0, 0));
    }

    [Fact]
    public void Filled_pyramids_keep_every_existing_tile_and_fall_back_for_missing_tiles()
    {
        var p = Make(filled: true);
        var cov = SurfaceTileCoverage.Create(p)!;
        foreach (var l in p.Layer("surface")!.Levels)
            foreach (var key in l.Tiles)
            {
                int c = (int)(key >> 32), r = (int)(uint)key;
                Assert.True(cov.IsComplete(l.Level, c, r));
                Assert.Empty(cov.Holes(l.Level, c, r));
            }
        var fb = cov.Fallback(3, 3, 3)!.Value;
        Assert.Equal((2, 1, 1), (fb.Level.Level, fb.Col, fb.Row));
    }

    [Fact]
    public void Older_render_versions_and_unbordered_maps_keep_their_previous_display()
    {
        Assert.Null(SurfaceTileCoverage.Create(Make(version: 4)));
        Assert.Null(SurfaceTileCoverage.Create(Make(map: "terminal")));
    }
}
