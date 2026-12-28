using TarkovOverlay.Maps.Local;
using TarkovOverlay.Maps.Local.Generator;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>Per-layer detail: the outdoor surface may stop at a coarser zoom than the interior/underground floors.</summary>
public class PerLayerZoomTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-perlayer-" + Guid.NewGuid().ToString("N"));
    public PerLayerZoomTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static string Levels(int first, int last)
    {
        var parts = new List<string>();
        for (int z = first; z <= last; z++)
        {
            int size = 2048 << z; // z1 = 4096 ... z6 = 131072
            int n = (size + 511) / 512;
            parts.Add($$"""{ "level": {{z}}, "size": {{size}}, "cols": {{n}}, "rows": {{n}}, "tiles": ["0_0", "1_1"] }""");
        }
        return string.Join(", ", parts);
    }

    private LocalTilePyramid Manifest(int surfaceMax, int floorMax)
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "woods_overview2k.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        var json = $$"""
            { "format": "tarkov-overlay-tiles", "version": 1, "map": "woods", "tile_size": 512,
              "overview": { "file": "woods_overview2k.jpg", "width": 2048, "height": 2048 },
              "registration": { "width": 8192, "height": 8192 },
              "detail_pixels_per_meter": 50.0,
              "layers": {
                "surface": { "transparent": false, "ext": "jpg", "levels": [ {{Levels(1, surfaceMax)}} ] },
                "floor_1": { "transparent": true, "levels": [ {{Levels(1, floorMax)}} ] },
                "underground": { "transparent": true, "levels": [ {{Levels(1, floorMax)}} ] }
              } }
            """;
        var reg = new LocalMapRegistration("woods", 8192, 8192, -762.7, 657.3, -969.1, 450.9);
        return LocalTilePyramid.Parse(json, dir, reg);
    }

    private static int? Selected(LocalTilePyramid p, string layer, double screenPxPerRegPx) =>
        TileViewportMath.SelectLevel(p.Layer(layer)!, screenPxPerRegPx, p.RegistrationWidth, p.OverviewWidth)?.Level;

    [Theory]
    [InlineData(9.0)]    // needs z6 (density 16) : floor gets z6, surface clamps to its own z5
    [InlineData(16.0)]   // z6 exactly 1:1
    [InlineData(40.0)]   // far beyond every level
    public void Deep_zoom_surface_clamps_to_its_max_while_floors_use_their_native_level(double screenPxPerRegPx)
    {
        var p = Manifest(surfaceMax: 5, floorMax: 6);
        Assert.Equal(5, p.Layer("surface")!.Levels.Max(l => l.Level));
        Assert.Equal(6, p.Layer("floor_1")!.Levels.Max(l => l.Level));
        Assert.Equal(5, Selected(p, "surface", screenPxPerRegPx));
        Assert.Equal(6, Selected(p, "floor_1", screenPxPerRegPx));
        Assert.Equal(6, Selected(p, "underground", screenPxPerRegPx));
    }

    [Theory]
    [InlineData(0.2, null, null)]
    [InlineData(0.5, 1, 1)]
    [InlineData(1.0, 2, 2)]
    [InlineData(2.0, 3, 3)]
    [InlineData(4.0, 4, 4)]
    [InlineData(8.0, 5, 5)]
    public void Moderate_zoom_picks_the_same_level_on_every_layer(double screenPxPerRegPx, int? surface, int? floor)
    {
        var p = Manifest(surfaceMax: 5, floorMax: 6);
        Assert.Equal(surface, Selected(p, "surface", screenPxPerRegPx));
        Assert.Equal(floor, Selected(p, "floor_1", screenPxPerRegPx));
    }

    [Fact]
    public void Surface_tiles_requested_at_deep_zoom_only_come_from_existing_surface_levels()
    {
        var p = Manifest(surfaceMax: 5, floorMax: 6);
        var level = TileViewportMath.SelectLevel(p.Layer("surface")!, 12, p.RegistrationWidth, p.OverviewWidth)!;
        Assert.Equal(5, level.Level);
        Assert.Equal(65536, level.Size);
        var visible = new TarkovOverlay.Maps.Geometry.MapRect(0, 0, 8192, 8192);
        var range = TileViewportMath.VisibleTiles(visible, level, 8192, 8192, p.TileSize);
        Assert.False(range.IsEmpty);
        Assert.True(range.Col1 < level.Cols && range.Row1 < level.Rows);
    }

    [Theory]
    [InlineData(9.0, 6)]
    [InlineData(5.0, 5)]
    [InlineData(2.0, 3)]
    public void Legacy_manifest_with_shared_max_zoom_selects_the_same_level_everywhere(double screenPxPerRegPx, int expected)
    {
        var p = Manifest(surfaceMax: 6, floorMax: 6);
        Assert.Equal(expected, Selected(p, "surface", screenPxPerRegPx));
        Assert.Equal(expected, Selected(p, "floor_1", screenPxPerRegPx));
        Assert.Equal(expected, Selected(p, "underground", screenPxPerRegPx));
    }

    // ---------------- generator command lines ----------------

    private MapGeneratorOptions Options()
    {
        var tools = Path.Combine(_root, "mapgen");
        Directory.CreateDirectory(Path.Combine(tools, "borders"));
        return new MapGeneratorOptions { EftDataFolder = Path.Combine(_root, "game"), OutputFolder = Path.Combine(_root, "out"), ToolsFolder = tools };
    }

    private static string? After(IReadOnlyList<string> args, string flag)
    {
        var i = args.ToList().IndexOf(flag);
        return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
    }

    private static readonly string[] BigOutdoor = { "woods", "shoreline", "lighthouse", "streets", "reserve", "customs", "interchange", "endoftheline", "terminal" };
    private static readonly string[] SmallIndoor = { "labs", "factory", "groundzero", "icebreaker" };

    [Fact]
    public void High_big_outdoor_maps_get_25_surface_and_50_floors()
    {
        var o = Options();
        o.Quality = MapGeneratorQuality.High;
        foreach (var map in BigOutdoor)
        {
            var a = MapGeneratorCommandBuilder.Render("python", o, map).Arguments;
            Assert.Equal("50", After(a, "--detail-ppm"));
            Assert.Equal("25", After(a, "--surface-ppm"));
        }
    }

    [Fact]
    public void High_small_indoor_maps_stay_50_everywhere()
    {
        var o = Options();
        o.Quality = MapGeneratorQuality.High;
        foreach (var map in SmallIndoor)
        {
            var a = MapGeneratorCommandBuilder.Render("python", o, map).Arguments;
            Assert.Equal("50", After(a, "--detail-ppm"));
            Assert.DoesNotContain("--surface-ppm", a);
        }
    }

    [Theory]
    [InlineData(MapGeneratorQuality.Balanced)]
    [InlineData(MapGeneratorQuality.Fast)]
    public void Lower_presets_keep_their_tiers_and_never_lower_the_surface(MapGeneratorQuality q)
    {
        var o = Options();
        o.Quality = q;
        foreach (var m in MapGeneratorCatalog.Maps)
        {
            var a = MapGeneratorCommandBuilder.Render("python", o, m.Id).Arguments;
            Assert.DoesNotContain("--surface-ppm", a);
            Assert.Null(m.SurfacePixelsPerMetre(q));
            double expected = m.Id == "the-labyrinth" ? (q == MapGeneratorQuality.Fast ? 32 : 50)
                : q == MapGeneratorQuality.Fast ? 16 : m.Size switch { MapSizeClass.Small => 32, MapSizeClass.Medium => 24, _ => 16 };
            Assert.Equal(expected, m.DetailPixelsPerMetre(q));
        }
    }

    [Fact]
    public void Surface_detail_never_exceeds_floor_detail()
    {
        foreach (var q in Enum.GetValues<MapGeneratorQuality>())
            foreach (var m in MapGeneratorCatalog.Maps)
                if (m.SurfacePixelsPerMetre(q) is double s)
                    Assert.True(s <= m.DetailPixelsPerMetre(q), $"{m.Id} {q}");
    }

    [Fact]
    public void High_quality_label_mentions_interiors_and_big_outdoor_surfaces()
    {
        var label = MapGeneratorCatalog.QualityLabel(MapGeneratorQuality.High);
        Assert.Contains("50 px/m interiors", label);
        Assert.Contains("25 px/m big outdoor surfaces", label);
    }
}
