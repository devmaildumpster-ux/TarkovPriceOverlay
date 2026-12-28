using System.Buffers.Binary;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Local;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>Tiled local maps: _tiles.json parsing, zoom-level selection, viewport → tile range, LRU eviction, tiled vs legacy fallback.</summary>
public class LocalTilePyramidTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-tiles-" + Guid.NewGuid().ToString("N"));
    private static readonly string[] NoDefaults = Array.Empty<string>();
    public LocalTilePyramidTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    // Synthetic data only: tiny placeholder PNG headers, never game renders.
    private static void WritePng(string file, int w, int h)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var b = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(b, 0);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8, 4), 13);
        "IHDR"u8.CopyTo(b.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16, 4), w);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20, 4), h);
        File.WriteAllBytes(file, b);
    }

    private static LocalMapRegistration Reg(int w = 8192, int h = 8192) => new("shoreline", w, h, -1000, 1120, -300, 1820);

    private string MakeMap(string map = "shoreline", bool overview = true)
    {
        var dir = Path.Combine(_root, map);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{map}_topdown_8192_registration.json"),
            $$"""
            { "map": "{{map}}", "width": 8192, "height": 8192,
              "world_bounds": { "min_x": -1000, "max_x": 1120, "min_z": -300, "max_z": 1820 },
              "orientation": { "north": "-Z (top, py=0)", "west": "+X (left, px=0)" } }
            """);
        WritePng(Path.Combine(dir, $"{map}_topdown_8192.png"), 8192, 8192);
        if (overview) WritePng(Path.Combine(dir, $"{map}_overview2k.png"), 2048, 2048);
        return dir;
    }

    private const string Manifest = """
        { "format": "tarkov-overlay-tiles", "version": 1, "map": "shoreline", "tile_size": 512,
          "overview": { "file": "shoreline_overview2k.png", "width": 2048, "height": 2048 },
          "registration": { "file": "shoreline_topdown_8192_registration.json", "width": 8192, "height": 8192 },
          "world_bounds": { "min_x": -1000, "max_x": 1120, "min_z": -300, "max_z": 1820 },
          "detail_pixels_per_meter": 20.0,
          "tile_path": "tiles/<layer>/z<level>/<col>_<row>.png",
          "layers": {
            "surface": { "transparent": false, "levels": [
              { "level": 1, "size": 16384, "cols": 32, "rows": 32, "pixels_per_meter": 7.7, "tiles": ["0_0", "5_6", "31_31", "40_0", "bad", "-1_2"] },
              { "level": 0, "size": 4096, "cols": 8, "rows": 8, "pixels_per_meter": 1.9, "tiles": ["1_1", "2_2"] },
              { "level": 2, "size": 32768, "cols": 64, "rows": 64, "pixels_per_meter": 15.5, "tiles": ["10_10"] }
            ] },
            "resort_1f": { "transparent": true, "pixel_rect": [100, 200, 3000, 2500], "overview": "tiles/resort_1f/overview.png",
              "levels": [ { "level": 0, "size": 16384, "cols": 32, "rows": 32, "tiles": ["3_3"] } ] }
          } }
        """;

    private static LocalTilePyramid Parse(string json, string dir) => LocalTilePyramid.Parse(json, dir, Reg());

    // ---------------- parsing ----------------

    [Fact]
    public void Parses_manifest_levels_sorted_coarsest_first_and_listed_tiles_only()
    {
        var dir = MakeMap();
        WritePng(Path.Combine(dir, "tiles", "resort_1f", "overview.png"), 750, 625);
        var p = Parse(Manifest, dir);
        Assert.Equal(512, p.TileSize);
        Assert.Equal(Path.Combine(Path.GetFullPath(dir), "shoreline_overview2k.png"), p.OverviewFile);
        Assert.Equal(2048, p.OverviewWidth);
        Assert.Equal(8192, p.RegistrationWidth);
        var s = p.Layer("surface")!;
        Assert.Equal(new[] { 4096, 16384, 32768 }, s.Levels.Select(l => l.Size));
        Assert.Equal(new[] { 0, 1, 2 }, s.Levels.Select(l => l.Level));
        var mid = s.Levels[1];
        Assert.Equal(3, mid.Tiles.Count); // out-of-range and malformed entries dropped
        Assert.True(mid.Has(5, 6));
        Assert.True(mid.Has(31, 31));
        Assert.False(mid.Has(40, 0));
        Assert.False(mid.Has(0, 1));
        Assert.Equal(7.7, mid.PixelsPerMeter, 3);
        var f = p.Layer("resort_1f")!;
        Assert.True(f.Transparent);
        Assert.Equal("tiles/resort_1f/overview.png", f.Overview);
        Assert.Equal(new MapRect(100, 200, 3000, 2500), f.PixelRect);
        Assert.Null(p.Layer("nope"));
        Assert.Equal(Path.Combine(dir, "tiles", "surface", "z1", "5_6.png"), p.TilePath("surface", 1, 5, 6));
    }

    [Fact]
    public void Missing_floor_overview_file_is_ignored()
    {
        var dir = MakeMap();
        Assert.Null(Parse(Manifest, dir).Layer("resort_1f")!.Overview);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"format\": \"something-else\", \"tile_size\": 512 }")]
    [InlineData("{ \"tile_size\": 16, \"overview\": { \"file\": \"shoreline_overview2k.png\", \"width\": 2048, \"height\": 2048 }, \"layers\": { \"surface\": {} } }")]
    [InlineData("{ \"tile_size\": 512, \"overview\": { \"file\": \"missing.png\", \"width\": 2048, \"height\": 2048 }, \"layers\": { \"surface\": {} } }")]
    [InlineData("{ \"tile_size\": 512, \"overview\": { \"file\": \"shoreline_overview2k.png\", \"width\": 9000, \"height\": 2048 }, \"layers\": { \"surface\": {} } }")]
    [InlineData("{ \"tile_size\": 512, \"overview\": { \"file\": \"../shoreline_overview2k.png\", \"width\": 2048, \"height\": 2048 }, \"layers\": { \"surface\": {} } }")]
    [InlineData("{ \"tile_size\": 512, \"overview\": { \"file\": \"shoreline_overview2k.png\", \"width\": 2048, \"height\": 2048 }, \"layers\": { \"floor\": {} } }")]
    [InlineData("{ \"tile_size\": 512, \"overview\": { \"file\": \"shoreline_overview2k.png\", \"width\": 2048, \"height\": 2048 }, \"registration\": { \"width\": 4096 }, \"layers\": { \"surface\": {} } }")]
    [InlineData("{ \"tile_size\": 512, \"overview\": { \"file\": \"shoreline_overview2k.png\", \"width\": 2048, \"height\": 2048 }, \"world_bounds\": { \"min_x\": -900, \"max_x\": 1120, \"min_z\": -300, \"max_z\": 1820 }, \"layers\": { \"surface\": {} } }")]
    public void Rejects_invalid_or_mismatched_manifests(string json)
    {
        var dir = MakeMap();
        Assert.ThrowsAny<Exception>(() => Parse(json, dir));
    }

    [Fact]
    public void Backslash_paths_are_normalised_and_rooted_paths_rejected()
    {
        Assert.Equal(Path.Combine("tiles", "a", "overview.png"), LocalTilePyramid.SafeRelative(@"tiles\a\overview.png"));
        Assert.Throws<FormatException>(() => LocalTilePyramid.SafeRelative(@"..\x.png"));
        Assert.Throws<FormatException>(() => LocalTilePyramid.SafeRelative("/x.png"));
        Assert.Throws<FormatException>(() => LocalTilePyramid.SafeRelative("C:/x.png"));
    }

    // ---------------- tiled vs legacy fallback ----------------

    [Fact]
    public void Discovery_picks_up_tiles_manifest_when_present()
    {
        var dir = MakeMap();
        File.WriteAllText(Path.Combine(dir, "shoreline_tiles.json"), Manifest);
        var m = LocalMapDiscovery.TryLoad(dir, "shoreline", _root, NoDefaults)!;
        Assert.NotNull(m.Tiles);
        Assert.Equal(3, m.Tiles!.Layer("surface")!.Levels.Count);
    }

    [Fact]
    public void Legacy_single_png_map_without_manifest_has_no_tiles()
    {
        var dir = MakeMap(overview: false);
        var m = LocalMapDiscovery.TryLoad(dir, "shoreline", _root, NoDefaults)!;
        Assert.Null(m.Tiles);
        Assert.True(File.Exists(m.SurfaceFile));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{ \"format\": \"tarkov-overlay-tiles\", \"tile_size\": 512, \"overview\": { \"file\": \"gone.png\", \"width\": 2048, \"height\": 2048 }, \"layers\": { \"surface\": {} } }")]
    public void Broken_manifest_falls_back_to_legacy_single_png(string json)
    {
        var dir = MakeMap();
        File.WriteAllText(Path.Combine(dir, "shoreline_tiles.json"), json);
        var m = LocalMapDiscovery.TryLoad(dir, "shoreline", _root, NoDefaults)!;
        Assert.Null(m.Tiles);
    }

    // ---------------- zoom-level selection ----------------

    private LocalTileLayer Surface()
    {
        var dir = MakeMap();
        return Parse(Manifest, dir).Layer("surface")!;
    }

    [Fact]
    public void Zoomed_out_uses_overview_only()
    {
        var s = Surface();
        // overview density 2048/8192 = 0.25 overview px per registration px: sharp while one overview px covers <= 1 screen px
        Assert.Null(TileViewportMath.SelectLevel(s, 0.1, 8192, 2048));
        Assert.Null(TileViewportMath.SelectLevel(s, 0.25, 8192, 2048));  // exactly 1:1
        Assert.Null(TileViewportMath.SelectLevel(s, 0, 8192, 2048));
        Assert.Null(TileViewportMath.SelectLevel(s, -3, 8192, 2048));
    }

    [Fact]
    public void Picks_coarsest_level_sharp_enough_for_the_screen()
    {
        var s = Surface();
        // screen px per level px = screenPxPerRegPx / (level size / 8192)
        Assert.Equal(4096, TileViewportMath.SelectLevel(s, 0.4, 8192, 2048)!.Size);   // overview 1.6 px/screen; 4096 level 0.8
        Assert.Equal(4096, TileViewportMath.SelectLevel(s, 0.5, 8192, 2048)!.Size);   // 4096 level exactly 1:1
        Assert.Equal(16384, TileViewportMath.SelectLevel(s, 0.8, 8192, 2048)!.Size);  // 4096 level 1.6 → 16384 level 0.4
        Assert.Equal(16384, TileViewportMath.SelectLevel(s, 2.0, 8192, 2048)!.Size);  // 16384 level exactly 1:1
        Assert.Equal(32768, TileViewportMath.SelectLevel(s, 3.0, 8192, 2048)!.Size);  // needs 32768 level (0.75)
    }

    [Fact]
    public void Beyond_finest_level_uses_finest_level()
    {
        var s = Surface();
        Assert.Equal(32768, TileViewportMath.SelectLevel(s, 50, 8192, 2048)!.Size);
    }

    [Fact]
    public void Moderate_zoom_where_overview_is_magnified_requests_detail()
    {
        // Regression: the comparison must divide by density, otherwise detail only appears once the overview is ~16x magnified.
        var s = Surface();
        Assert.NotNull(TileViewportMath.SelectLevel(s, 1.0, 8192, 2048)); // one overview px spans 4 screen px
    }

    [Fact]
    public void Layer_without_levels_sharper_than_overview_returns_null()
    {
        var layer = new LocalTileLayer { Id = "surface", Levels = new[] { new LocalTileLevel { Level = 0, Size = 1024, Cols = 2, Rows = 2, Tiles = new HashSet<long>() } } };
        Assert.Null(TileViewportMath.SelectLevel(layer, 50, 8192, 2048));
        Assert.Null(TileViewportMath.SelectLevel(new LocalTileLayer { Id = "x", Levels = Array.Empty<LocalTileLevel>() }, 50, 8192, 2048));
    }

    // ---------------- viewport → tile range ----------------

    [Fact]
    public void Visible_registration_rect_inverts_the_view_transform()
    {
        double unit = Reg().Unit; // 512/8192 = 1/16
        Assert.Equal(1.0 / 16, unit, 9);
        // scale 2 screen px per map unit, offset (100, 50), view 800×600
        var r = TileViewportMath.VisibleRegistrationRect(800, 600, 2, 100, 50, unit);
        Assert.Equal((0 - 100) / 2.0 / unit, r.X, 6);
        Assert.Equal((0 - 50) / 2.0 / unit, r.Y, 6);
        Assert.Equal(800 / 2.0 / unit, r.Width, 6);
        Assert.Equal(600 / 2.0 / unit, r.Height, 6);
        var bad = TileViewportMath.VisibleRegistrationRect(800, 600, 0, 0, 0, unit);
        Assert.Equal(0, bad.Width);
    }

    private static LocalTileLevel Level(int size, int tile = 512) =>
        new() { Level = 0, Size = size, Cols = (size + tile - 1) / tile, Rows = (size + tile - 1) / tile, Tiles = new HashSet<long>() };

    [Fact]
    public void Tile_range_covers_visible_area_plus_margin_and_clamps_to_grid()
    {
        var lvl = Level(16384); // 32×32 tiles, 2 level px per registration px
        // visible registration [1000, 1500) × [2000, 2300) → level px [2000, 3000) × [4000, 4600) → cols 3..5, rows 7..8
        var r = TileViewportMath.VisibleTiles(new MapRect(1000, 2000, 500, 300), lvl, 8192, 8192, 512, margin: 0);
        Assert.Equal(new TileRange(3, 5, 7, 8), r);
        var m = TileViewportMath.VisibleTiles(new MapRect(1000, 2000, 500, 300), lvl, 8192, 8192, 512);
        Assert.Equal(new TileRange(2, 6, 6, 9), m);
        Assert.Equal(5 * 4, m.Count);

        var corner = TileViewportMath.VisibleTiles(new MapRect(-500, -500, 600, 600), lvl, 8192, 8192, 512);
        Assert.Equal(0, corner.Col0);
        Assert.Equal(0, corner.Row0);

        var far = TileViewportMath.VisibleTiles(new MapRect(-5000, -5000, 100, 100), lvl, 8192, 8192, 512);
        Assert.True(far.IsEmpty);
        var past = TileViewportMath.VisibleTiles(new MapRect(9000, 10, 100, 100), lvl, 8192, 8192, 512);
        Assert.True(past.IsEmpty);
        Assert.True(TileViewportMath.VisibleTiles(new MapRect(0, 0, 0, 0), lvl, 8192, 8192, 512).IsEmpty);
    }

    [Fact]
    public void Whole_map_visible_covers_every_tile()
    {
        var lvl = Level(4096);
        var r = TileViewportMath.VisibleTiles(new MapRect(0, 0, 8192, 8192), lvl, 8192, 8192, 512);
        Assert.Equal(new TileRange(0, 7, 0, 7), r);
        Assert.Equal(64, r.Count);
    }

    [Fact]
    public void Tile_rects_tile_the_registration_without_gaps_and_clip_edges()
    {
        var lvl = Level(10000); // 20 cols, last tile 272 px
        var a = TileViewportMath.TileRegistrationRect(lvl, 0, 0, 8192, 8192, 512);
        var b = TileViewportMath.TileRegistrationRect(lvl, 1, 0, 8192, 8192, 512);
        Assert.Equal(0, a.X);
        Assert.Equal(a.X + a.Width, b.X, 9);
        Assert.Equal(512 * 8192.0 / 10000, a.Width, 9);
        var last = TileViewportMath.TileRegistrationRect(lvl, 19, 19, 8192, 8192, 512);
        Assert.Equal(8192, last.X + last.Width, 6);
        Assert.Equal(8192, last.Y + last.Height, 6);
        Assert.Equal(272 * 8192.0 / 10000, last.Width, 6);
    }

    [Fact]
    public void Tile_under_a_screen_point_is_in_the_visible_range()
    {
        // Round trip: a registration point mapped to screen and back lands in the same tile.
        double unit = Reg().Unit, scale = 3.0, ox = -1234.5, oy = 77;
        var lvl = Level(32768);
        double regX = 4321, regY = 2222;
        double sx = regX * unit * scale + ox, sy = regY * unit * scale + oy;
        double backX = (sx - ox) / scale / unit, backY = (sy - oy) / scale / unit;
        Assert.Equal(regX, backX, 6);
        var vis = TileViewportMath.VisibleRegistrationRect(1920, 1080, scale, ox, oy, unit);
        var range = TileViewportMath.VisibleTiles(vis, lvl, 8192, 8192, 512, margin: 0);
        double k = 32768.0 / 8192;
        int col = (int)(regX * k / 512), row = (int)(regY * k / 512);
        bool onScreen = sx >= 0 && sx < 1920 && sy >= 0 && sy < 1080;
        Assert.Equal(onScreen, range.Contains(col, row));
    }

    // ---------------- LRU ----------------

    [Fact]
    public void Lru_evicts_least_recently_used_and_reports_it()
    {
        var lru = new LruCache<string, int>(3);
        var evicted = new List<string>();
        lru.Evicted += (k, _) => evicted.Add(k);
        lru.Set("a", 1); lru.Set("b", 2); lru.Set("c", 3);
        Assert.True(lru.TryGet("a", out var va)); // a becomes most recent
        Assert.Equal(1, va);
        lru.Set("d", 4); // evicts b
        Assert.Equal(new[] { "b" }, evicted);
        Assert.False(lru.Contains("b"));
        Assert.True(lru.Contains("a") && lru.Contains("c") && lru.Contains("d"));
        Assert.Equal(3, lru.Count);
        lru.Set("c", 30); // replace, no growth
        Assert.Equal(3, lru.Count);
        Assert.True(lru.TryGet("c", out var vc));
        Assert.Equal(30, vc);
        Assert.False(lru.TryGet("zz", out _));
        lru.Clear();
        Assert.Equal(0, lru.Count);
    }

    [Fact]
    public void Lru_keep_protects_visible_entries_and_allows_temporary_overflow()
    {
        var lru = new LruCache<int, int>(2);
        var visible = new HashSet<int> { 1, 2, 3 };
        lru.Set(1, 1); lru.Set(2, 2);
        lru.Set(3, 3, k => visible.Contains(k));
        Assert.Equal(3, lru.Count); // everything cached is on screen: overflow allowed
        visible.Remove(1);
        visible.Add(4);
        lru.Set(4, 4, k => visible.Contains(k)); // 1 is off screen and evicted; 2, 3, 4 stay on screen
        Assert.False(lru.Contains(1));
        Assert.True(lru.Contains(2) && lru.Contains(3) && lru.Contains(4));
        Assert.Equal(3, lru.Count);
        visible.Remove(4);
        lru.Set(7, 7, k => visible.Contains(k)); // 7 is off screen: it is the one dropped, visible tiles stay
        Assert.False(lru.Contains(7));
        Assert.True(lru.Contains(2) && lru.Contains(3));
        visible.Clear();
        lru.Set(5, 5, k => visible.Contains(k));
        lru.Set(6, 6, k => visible.Contains(k));
        Assert.Equal(2, lru.Count); // nothing protected: back to the bound
                Assert.Throws<ArgumentOutOfRangeException>(() => new LruCache<int, int>(0));
    }
}
