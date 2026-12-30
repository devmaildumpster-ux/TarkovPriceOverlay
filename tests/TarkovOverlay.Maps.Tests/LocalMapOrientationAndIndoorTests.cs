using System.Buffers.Binary;
using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Local;
using TarkovOverlay.Maps.Local.Generator;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>
/// Local map display orientation (matching tarkov.dev coordinateRotation), rotated tile viewport math,
/// indoor roof filtering, floor-band gap closing, and compatibility with every shipped manifest version
/// (v1.9.0-beta.4 through v1.9.0, plus render_version 2).
/// </summary>
public class LocalMapOrientationAndIndoorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-localorient-" + Guid.NewGuid().ToString("N"));
    public LocalMapOrientationAndIndoorTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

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

    private static void WriteJpeg(string file, int w, int h)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var b = new byte[]
        {
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00,
            0xFF, 0xC4, 0x00, 0x02,
            0xFF, 0xC0, 0x00, 0x0B, 0x08, 0, 0, 0, 0, 0x01, 0x01, 0x11, 0x00,
            0xFF, 0xD9
        };
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(17, 2), (ushort)h);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(19, 2), (ushort)w);
        File.WriteAllBytes(file, b);
    }

    private static string Reg(string map, int w = 8192, int h = 8192, double minX = -72.2, double maxX = 98.2, double minZ = -81.3, double maxZ = 89.1) =>
        $$"""
        { "map": "{{map}}", "width": {{w}}, "height": {{h}},
          "world_bounds": { "min_x": {{minX}}, "max_x": {{maxX}}, "min_z": {{minZ}}, "max_z": {{maxZ}} },
          "orientation": { "north": "-Z (top, py=0)", "west": "+X (left, px=0)" } }
        """;

    private static MapDefinition StdWithRotation(string key, double coordRotation) => new()
    {
        Key = key,
        GroupName = key,
        Transform = new[] { 1.0, 0.0, 1.0, 0.0 },
        CoordinateRotation = coordRotation,
        Bounds = new IReadOnlyList<double>[] { new[] { -100.0, -100.0 }, new[] { 100.0, 100.0 } },
    };

    // ---------------- orientation & world-point projection ----------------

    [Theory]
    [InlineData("woods", 180, 0)]
    [InlineData("customs", 180, 0)]
    [InlineData("groundzero", 180, 0)]
    [InlineData("factory", 90, 90)]
    [InlineData("labs", 270, 270)]
    [InlineData("the-labyrinth", 270, 270)]
    public void Display_rotation_matches_tarkov_dev_fallback_definitions(string localMap, double expectedCoordRot, int expectedDisplayCw)
    {
        var defs = MapDataService.LoadFallbackDefinitions();
        var std = MapDefinitionParser.Resolve(defs, LocalMapDiscovery.OverlayKey(localMap))!;
        Assert.Equal(expectedCoordRot, std.CoordinateRotation, 6);
        Assert.Equal(expectedDisplayCw, LocalMapRegistration.DisplayRotationCw(localMap, std));
        // Fallback table when standard definition is null agrees with maps.fallback.json.
        Assert.Equal(expectedDisplayCw, LocalMapRegistration.DisplayRotationCw(localMap, null));
    }

    [Theory]
    [InlineData(180, 0)]
    [InlineData(90, 90)]
    [InlineData(0, 180)]
    [InlineData(270, 270)]
    public void Projection_maps_all_four_world_corners_to_exact_rotated_display_corners(double stdCoordRot, int expectedRotCw)
    {
        // Use non-square image (8192 x 4096) so X/Y swaps on 90/270 are strictly verified.
        var dir = Path.Combine(_root, $"rot_{expectedRotCw}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "woods_topdown_8192_registration.json"),
            Reg("woods", w: 8192, h: 4096, minX: -100, maxX: 300, minZ: -50, maxZ: 150));
        WritePng(Path.Combine(dir, "woods_topdown_8192.png"), 8192, 4096);

        var local = LocalMapDiscovery.TryLoad(dir, "woods")!;
        var std = StdWithRotation("woods", stdCoordRot);
        var def = local.CreateDefinition(std, "woods");
        var r = local.Registration;
        double wu = r.Width * r.Unit;
        double hu = r.Height * r.Unit;

        Assert.Equal(expectedRotCw, def.LocalDisplayRotationCw);
        Assert.Equal(CompassMath.MapNorthYaw(std.Projection), CompassMath.MapNorthYaw(def.Projection), 6);

        // Native corners: NW=(MaxX, MinZ)->(0,0), NE=(MinX, MinZ)->(W,0), SW=(MaxX, MaxZ)->(0,H), SE=(MinX, MaxZ)->(W,H)
        var nw = def.Projection.ToMap(r.MaxX, r.MinZ);
        var ne = def.Projection.ToMap(r.MinX, r.MinZ);
        var sw = def.Projection.ToMap(r.MaxX, r.MaxZ);
        var se = def.Projection.ToMap(r.MinX, r.MaxZ);

        switch (expectedRotCw)
        {
            case 0:
                AssertPoint(new MapPoint(0, 0), nw);
                AssertPoint(new MapPoint(wu, 0), ne);
                AssertPoint(new MapPoint(0, hu), sw);
                AssertPoint(new MapPoint(wu, hu), se);
                break;
            case 90: // 90 deg CW: (u, v) -> (H - v, u)
                AssertPoint(new MapPoint(hu, 0), nw);
                AssertPoint(new MapPoint(hu, wu), ne);
                AssertPoint(new MapPoint(0, 0), sw);
                AssertPoint(new MapPoint(0, wu), se);
                break;
            case 180: // 180 deg: (u, v) -> (W - u, H - v)
                AssertPoint(new MapPoint(wu, hu), nw);
                AssertPoint(new MapPoint(0, hu), ne);
                AssertPoint(new MapPoint(wu, 0), sw);
                AssertPoint(new MapPoint(0, 0), se);
                break;
            case 270: // 90 deg CCW: (u, v) -> (v, W - u)
                AssertPoint(new MapPoint(0, wu), nw);
                AssertPoint(new MapPoint(0, 0), ne);
                AssertPoint(new MapPoint(hu, wu), sw);
                AssertPoint(new MapPoint(hu, 0), se);
                break;
        }

        // BoundsRect matches DisplayPlacement for every rotation.
        var placed = r.DisplayPlacement(expectedRotCw);
        var bounds = def.BoundsRect;
        Assert.Equal(placed.X, bounds.X, 6);
        Assert.Equal(placed.Y, bounds.Y, 6);
        Assert.Equal(placed.Width, bounds.Width, 6);
        Assert.Equal(placed.Height, bounds.Height, 6);

        // Round-trip an interior point through ToMap -> ToGame.
        var p = def.Projection.ToMap(42.5, 17.25);
        var (gx, gz) = def.Projection.ToGame(p);
        Assert.Equal(42.5, gx, 6);
        Assert.Equal(17.25, gz, 6);

        // Screen heading matches the standard tarkov.dev projection for all 4 cardinal yaws.
        foreach (var yaw in new[] { 0.0, 90.0, 180.0, 270.0 })
            Assert.Equal(std.Projection.ScreenHeading(0, 0, yaw), def.Projection.ScreenHeading(0, 0, yaw), 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Rotated_tile_viewport_maps_display_top_left_to_exact_native_quadrant(int rotCw)
    {
        // Non-square 800 x 400 registration, unit = 1, scale = 1, offset = (0, 0).
        // Viewport covers display [0..100, 0..50].
        var native = TileViewportMath.VisibleRegistrationRect(100, 50, scale: 1, ox: 0, oy: 0, unit: 1,
            displayRotationCw: rotCw, regWidth: 800, regHeight: 400);
        switch (rotCw)
        {
            case 0:
                AssertRect(new MapRect(0, 0, 100, 50), native);
                break;
            case 90:
                // Display (0..100, 0..50) -> native u in [0..50], v in [400-100..400-0] = [300..400]
                AssertRect(new MapRect(0, 300, 50, 100), native);
                break;
            case 180:
                AssertRect(new MapRect(700, 350, 100, 50), native);
                break;
            case 270:
                // Display (0..100, 0..50) -> native u in [800-50..800-0] = [750..800], v in [0..100]
                AssertRect(new MapRect(750, 0, 50, 100), native);
                break;
        }
    }

    [Fact]
    public void Factory_playable_borders_register_inside_rotated_bounds()
    {
        var defs = MapDataService.LoadFallbackDefinitions();
        var std = MapDefinitionParser.Resolve(defs, "factory")!;
        var dir = Path.Combine(_root, "factory_borders");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "factory_topdown_8192_registration.json"), Reg("factory"));
        WriteJpeg(Path.Combine(dir, "factory_topdown_8192.jpg"), 8192, 8192);

        var def = LocalMapDiscovery.TryLoad(dir, "factory")!.CreateDefinition(std, "factory");
        var shapes = MapBorders.Project("factory", def.Projection);
        Assert.NotEmpty(shapes);
        var bounds = def.BoundsRect;
        foreach (var shape in shapes)
            foreach (var pt in shape)
                Assert.True(bounds.Contains(pt), $"Border point {pt} outside rotated bounds {bounds}");
    }

    // ---------------- backwards-compatible manifest fixtures (beta.4 -> v1.9.0 -> v2) ----------------

    [Fact]
    public void Beta4_legacy_8k_png_factory_filters_roofs_closes_gaps_and_defaults_to_ground_floor()
    {
        // Fixture shaped like v1.9.0-beta.4: 8K PNG surface, PNG floor layers, no _tiles.json, no render_version, no coverage_pct.
        var dir = Path.Combine(_root, "beta4_factory", "factory");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "factory_topdown_8192_registration.json"), Reg("factory"));
        WritePng(Path.Combine(dir, "factory_topdown_8192.png"), 8192, 8192);
        for (int i = 1; i <= 6; i++)
            WritePng(Path.Combine(dir, $"factory_topdown_layer_floor_{i}.png"), 4096, 4096);

        File.WriteAllText(Path.Combine(dir, "factory_topdown_layers.json"), """
        {
          "map": "factory", "width": 8192, "height": 8192,
          "world_bounds": { "min_x": -72.2, "max_x": 98.2, "min_z": -81.3, "max_z": 89.1 },
          "layers": [
            { "id": "surface", "name": "Surface", "file": "factory_topdown_8192.png", "mode": "surface", "pixel_rect": [0, 0, 8192, 8192], "player_y_min": -999, "player_y_max": 999, "footprints": [] },
            { "id": "floor_1", "name": "Floor 1 (Y -3.7..-0.6m)", "file": "factory_topdown_layer_floor_1.png", "mode": "abs_y", "clip_y_min": -3.7, "clip_y_max": -0.6, "player_y_min": -4.0, "player_y_max": -0.4, "pixel_rect": [14, 0, 7714, 7256], "footprints": [[-47.6, -81.3, 76.9, 68.5]] },
            { "id": "floor_2", "name": "Floor 2 (Y -0.7..2.5m)", "file": "factory_topdown_layer_floor_2.png", "mode": "abs_y", "clip_y_min": -0.7, "clip_y_max": 2.5, "player_y_min": -1.0, "player_y_max": 2.7, "pixel_rect": [0, 0, 8048, 7444], "footprints": [[-66.9, -81.3, 74.9, 73.8]] },
            { "id": "floor_3", "name": "Floor 3 (Y 3.3..6.5m)", "file": "factory_topdown_layer_floor_3.png", "mode": "abs_y", "clip_y_min": 3.3, "clip_y_max": 6.5, "player_y_min": 3.0, "player_y_max": 6.7, "pixel_rect": [16, 220, 7888, 7148], "footprints": [[-23.6, -76.6, 79.6, 42.5]] },
            { "id": "floor_4", "name": "Floor 4 (Y 11.3..14.4m)", "file": "factory_topdown_layer_floor_4.png", "mode": "abs_y", "clip_y_min": 11.3, "clip_y_max": 14.4, "player_y_min": 11.0, "player_y_max": 14.6, "pixel_rect": [1138, 1426, 6116, 5632], "footprints": [[-40, -60, 60, 50]] },
            { "id": "floor_5", "name": "Floor 5 (Y 14.3..17.5m)", "file": "factory_topdown_layer_floor_5.png", "mode": "abs_y", "clip_y_min": 14.3, "clip_y_max": 17.5, "player_y_min": 14.0, "player_y_max": 17.7, "pixel_rect": [1142, 1688, 5550, 5326], "footprints": [[-40, -60, 60, 50]] },
            { "id": "floor_6", "name": "Floor 6 (Y 19.3..22.6m)", "file": "factory_topdown_layer_floor_6.png", "mode": "abs_y", "clip_y_min": 19.3, "clip_y_max": 22.6, "player_y_min": 19.0, "player_y_max": 22.8, "pixel_rect": [1384, 1668, 5022, 5318], "footprints": [[-40, -60, 60, 50]] }
          ]
        }
        """);

        var m = LocalMapDiscovery.TryLoad(dir, "factory")!;
        Assert.True(m.IsIndoor);
        Assert.False(m.SurfaceIsGround);
        Assert.Equal(0, m.RenderVersion);
        Assert.Equal("floor_2", m.EffectiveDefault.Id);
        // Roof slices floor_4..6 are dropped; roof Surface is hidden from Choices.
        Assert.Equal(new[] { "Auto", "1F", "2F", "3F" }, m.Choices().Select(c => c.Name).ToArray());
        // No position or Auto Off -> ground floor (floor_2), not roof.
        Assert.Equal("floor_2", m.Shown("auto", null, AutoLayerMode.All).Id);
        Assert.Equal("floor_2", m.Shown("auto", new Vec3(0, 4.0, 0), AutoLayerMode.Off).Id);
        // Exact matches + real gap heights (Y=2.75 between floor_2 and floor_3, Y=9.58 above floor_3).
        Assert.Equal("floor_1", m.Select(new Vec3(0, -2.0, 0)).Id);
        Assert.Equal("floor_2", m.Select(new Vec3(0, 1.0, 0)).Id);
        Assert.Equal("floor_2", m.Select(new Vec3(0, 2.75, 0)).Id);
        Assert.Equal("floor_3", m.Select(new Vec3(0, 4.5, 0)).Id);
        Assert.Equal("floor_3", m.Select(new Vec3(0, 9.58, 0)).Id);
        // Below lowest floor -> lowest floor.
        Assert.Equal("floor_1", m.Select(new Vec3(0, -6.0, 0)).Id);
        // Generator UI hints that re-generating brings improvements.
        Assert.True(MapGeneratorCatalog.NeedsRegenerateHint(Path.Combine(_root, "beta4_factory"), "factory"));
    }

    [Fact]
    public void Beta5_tiled_png_labs_without_ext_or_jpg_tiles_rotates_ccw_and_filters_roof()
    {
        // Fixture shaped like v1.9.0-beta.5/6: tiled PNG pyramid without ext/jpg_tiles/render_version.
        var root = Path.Combine(_root, "beta5_labs");
        var dir = Path.Combine(root, "labs");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "labs_topdown_8192_registration.json"),
            Reg("labs", minX: -300, maxX: -60, minZ: -500, maxZ: -180));
        WritePng(Path.Combine(dir, "labs_topdown_overview2k.png"), 2048, 2048);
        for (int i = 1; i <= 4; i++)
            WritePng(Path.Combine(dir, "tiles", $"floor_{i}", "overview.png"), 1024, 1024);

        File.WriteAllText(Path.Combine(dir, "labs_tiles.json"), """
        {
          "format": "tarkov-overlay-tiles", "version": 1, "map": "labs", "tile_size": 512,
          "overview": { "file": "labs_topdown_overview2k.png", "width": 2048, "height": 2048 },
          "world_bounds": { "min_x": -300, "max_x": -60, "min_z": -500, "max_z": -180 },
          "layers": {
            "surface": { "transparent": false, "levels": [ { "level": 0, "size": 4096, "cols": 8, "rows": 8, "tiles": [[0,0]] } ] },
            "floor_1": { "transparent": true, "overview": "tiles/floor_1/overview.png", "levels": [] },
            "floor_2": { "transparent": true, "overview": "tiles/floor_2/overview.png", "levels": [] },
            "floor_3": { "transparent": true, "overview": "tiles/floor_3/overview.png", "levels": [] },
            "floor_4": { "transparent": true, "overview": "tiles/floor_4/overview.png", "levels": [] }
          }
        }
        """);
        File.WriteAllText(Path.Combine(dir, "labs_topdown_layers.json"), """
        {
          "map": "labs", "width": 8192, "height": 8192,
          "world_bounds": { "min_x": -300, "max_x": -60, "min_z": -500, "max_z": -180 },
          "layers": [
            { "id": "surface", "name": "Surface", "file": "labs_topdown_overview2k.png", "mode": "surface", "pixel_rect": [0, 0, 8192, 8192], "player_y_min": -999, "player_y_max": 999, "footprints": [] },
            { "id": "floor_1", "name": "Floor 1", "file": "tiles/floor_1/overview.png", "mode": "abs_y", "clip_y_min": -4.7, "clip_y_max": -1.5, "player_y_min": -5.0, "player_y_max": -1.3, "pixel_rect": [828, 452, 6662, 7506], "coverage_pct": 16.4, "footprints": [[-280, -470, -90, -200]] },
            { "id": "floor_2", "name": "Floor 2", "file": "tiles/floor_2/overview.png", "mode": "abs_y", "clip_y_min": -0.2, "clip_y_max": 3.0, "player_y_min": -0.5, "player_y_max": 3.2, "pixel_rect": [622, 308, 6938, 7884], "coverage_pct": 43.8, "footprints": [[-280, -470, -90, -200]] },
            { "id": "floor_3", "name": "Floor 3", "file": "tiles/floor_3/overview.png", "mode": "abs_y", "clip_y_min": 3.8, "clip_y_max": 6.9, "player_y_min": 3.5, "player_y_max": 7.1, "pixel_rect": [828, 0, 6646, 8192], "coverage_pct": 25.1, "footprints": [[-280, -470, -90, -200]] },
            { "id": "floor_4", "name": "Floor 4", "file": "tiles/floor_4/overview.png", "mode": "abs_y", "clip_y_min": 6.8, "clip_y_max": 10.1, "player_y_min": 6.5, "player_y_max": 10.3, "pixel_rect": [978, 0, 6506, 8192], "coverage_pct": 28.8, "footprints": [[-280, -470, -90, -200]] }
          ]
        }
        """);

        var m = LocalMapDiscovery.TryLoad(dir, "labs")!;
        Assert.Equal("floor_2", m.EffectiveDefault.Id);
        // floor_4 (roof slabs at 6.8..10.1m) is dropped.
        Assert.Equal(new[] { "Auto", "1F", "2F", "3F" }, m.Choices().Select(c => c.Name).ToArray());
        // Gap between floor_2 (3.2) and floor_3 (3.5) picks floor_2.
        Assert.Equal("floor_2", m.Select(new Vec3(-180, 3.35, -350)).Id);
        // Rotated 270 deg CW (90 deg CCW) to match tarkov.dev Labs.
        var defs = MapDataService.LoadFallbackDefinitions();
        var std = MapDefinitionParser.Resolve(defs, "the-lab")!;
        var def = m.CreateDefinition(std, "the-lab");
        Assert.Equal(270, def.LocalDisplayRotationCw);
        Assert.Equal(270, def.CoordinateRotation);
        Assert.True(MapGeneratorCatalog.NeedsRegenerateHint(root, "labs"));
    }

    [Fact]
    public void Beta7_to_v190_tiles_only_jpeg_labyrinth_and_outdoor_woods_behave_correctly()
    {
        // Fixture shaped like v1.9.0-beta.7..v1.9.0: tiles-only JPEG surface with ext/jpg_tiles, no 8K file, no render_version.
        var root = Path.Combine(_root, "v190_mixed");
        var labDir = Path.Combine(root, "the-labyrinth");
        Directory.CreateDirectory(labDir);
        File.WriteAllText(Path.Combine(labDir, "the-labyrinth_topdown_8192_registration.json"),
            Reg("the-labyrinth", minX: -60, maxX: 60, minZ: -50, maxZ: 80));
        WriteJpeg(Path.Combine(labDir, "the-labyrinth_topdown_overview2k.jpg"), 2048, 2048);
        WritePng(Path.Combine(labDir, "tiles", "floor_1", "overview.png"), 1024, 1024);
        File.WriteAllText(Path.Combine(labDir, "the-labyrinth_tiles.json"), """
        {
          "format": "tarkov-overlay-tiles", "version": 1, "map": "the-labyrinth", "tile_size": 512,
          "overview": { "file": "the-labyrinth_topdown_overview2k.jpg", "width": 2048, "height": 2048 },
          "world_bounds": { "min_x": -60, "max_x": 60, "min_z": -50, "max_z": 80 },
          "layers": {
            "surface": { "transparent": false, "ext": "jpg", "levels": [ { "level": 0, "size": 4096, "cols": 8, "rows": 8, "tiles": [[0,0]] } ] },
            "floor_1": { "transparent": true, "ext": "png", "overview": "tiles/floor_1/overview.png", "levels": [ { "level": 0, "size": 4096, "cols": 8, "rows": 8, "tiles": [[0,0]], "jpg_tiles": [[0,0]] } ] }
          }
        }
        """);
        File.WriteAllText(Path.Combine(labDir, "the-labyrinth_topdown_layers.json"), """
        {
          "map": "the-labyrinth", "width": 8192, "height": 8192,
          "world_bounds": { "min_x": -60, "max_x": 60, "min_z": -50, "max_z": 80 },
          "layers": [
            { "id": "surface", "name": "Surface", "file": "the-labyrinth_topdown_overview2k.jpg", "mode": "surface", "pixel_rect": [0, 0, 8192, 8192], "player_y_min": -999, "player_y_max": 999, "footprints": [] },
            { "id": "floor_1", "name": "Floor 1", "file": "tiles/floor_1/overview.png", "mode": "abs_y", "clip_y_min": -1.0, "clip_y_max": 2.5, "player_y_min": -1.3, "player_y_max": 2.7, "pixel_rect": [100, 100, 7000, 7000], "coverage_pct": 55.0, "footprints": [[-50, -40, 50, 70]] }
          ]
        }
        """);

        var lab = LocalMapDiscovery.TryLoad(labDir, "the-labyrinth")!;
        Assert.Equal("floor_1", lab.EffectiveDefault.Id);
        var labDef = lab.CreateDefinition(null, "the-labyrinth");
        Assert.Equal(270, labDef.LocalDisplayRotationCw);
        Assert.True(MapGeneratorCatalog.NeedsRegenerateHint(root, "the-labyrinth"));

        // Outdoor map (Woods) built without render_version: regenerate hint, 0 deg display rotation.
        var woodsDir = Path.Combine(root, "woods");
        Directory.CreateDirectory(woodsDir);
        File.WriteAllText(Path.Combine(woodsDir, "woods_topdown_8192_registration.json"), Reg("woods"));
        WriteJpeg(Path.Combine(woodsDir, "woods_topdown_8192.jpg"), 8192, 8192);
        var woods = LocalMapDiscovery.TryLoad(woodsDir, "woods")!;
        Assert.False(woods.IsIndoor);
        Assert.Equal(0, woods.CreateDefinition(null, "woods").LocalDisplayRotationCw);
        Assert.True(MapGeneratorCatalog.NeedsRegenerateHint(root, "woods"));
    }

    [Fact]
    public void Render_version_3_indoor_factory_keeps_cutaway_surface_and_prompts_for_decal_fix()
    {
        var root = Path.Combine(_root, "v3_factory");
        var dir = Path.Combine(root, "factory");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "factory_topdown_8192_registration.json"), Reg("factory"));
        WriteJpeg(Path.Combine(dir, "factory_topdown_overview2k.jpg"), 2048, 2048);
        WritePng(Path.Combine(dir, "tiles", "floor_1", "overview.png"), 1024, 1024);
        WritePng(Path.Combine(dir, "tiles", "floor_2", "overview.png"), 1024, 1024);
        File.WriteAllText(Path.Combine(dir, "factory_tiles.json"), """
        {
          "format": "tarkov-overlay-tiles", "version": 1, "render_version": 3, "map": "factory", "tile_size": 512,
          "overview": { "file": "factory_topdown_overview2k.jpg", "width": 2048, "height": 2048 },
          "world_bounds": { "min_x": -72.2, "max_x": 98.2, "min_z": -81.3, "max_z": 89.1 },
          "layers": {
            "surface": { "transparent": false, "ext": "jpg", "levels": [] },
            "floor_1": { "transparent": true, "ext": "png", "overview": "tiles/floor_1/overview.png", "levels": [] },
            "floor_2": { "transparent": true, "ext": "png", "overview": "tiles/floor_2/overview.png", "levels": [] }
          }
        }
        """);
        File.WriteAllText(Path.Combine(dir, "factory_topdown_layers.json"), """
        {
          "map": "factory", "render_version": 3, "surface_is_ground": true, "width": 8192, "height": 8192,
          "world_bounds": { "min_x": -72.2, "max_x": 98.2, "min_z": -81.3, "max_z": 89.1 },
          "layers": [
            { "id": "surface", "name": "Surface", "file": "factory_topdown_overview2k.jpg", "mode": "surface", "pixel_rect": [0, 0, 8192, 8192], "player_y_min": -999, "player_y_max": 999, "footprints": [] },
            { "id": "floor_1", "name": "Floor 1", "file": "tiles/floor_1/overview.png", "mode": "abs_y", "clip_y_min": -3.7, "clip_y_max": -0.6, "player_y_min": -5.7, "player_y_max": -0.4, "pixel_rect": [14, 0, 7714, 7256], "footprints": [[-47.6, -81.3, 76.9, 68.5]] },
            { "id": "floor_2", "name": "Floor 2", "file": "tiles/floor_2/overview.png", "mode": "abs_y", "clip_y_min": -0.7, "clip_y_max": 2.5, "player_y_min": -1.0, "player_y_max": 6.5, "pixel_rect": [0, 0, 8048, 7444], "footprints": [[-66.9, -81.3, 74.9, 73.8]] }
          ]
        }
        """);

        var m = LocalMapDiscovery.TryLoad(dir, "factory")!;
        Assert.True(m.SurfaceIsGround);
        Assert.False(m.HideRoofSurface);
        Assert.Equal(3, m.RenderVersion);
        Assert.Equal("surface", m.EffectiveDefault.Id);
        Assert.Equal(new[] { "Auto", "Surface", "1F", "2F" }, m.Choices().Select(c => c.Name).ToArray());
        Assert.Equal(3, MapGeneratorCatalog.RenderVersion(root, "factory"));
        Assert.True(MapGeneratorCatalog.NeedsRegenerateHint(root, "factory"));
    }

    [Theory]
    [InlineData("factory")]
    [InlineData("labs")]
    [InlineData("the-labyrinth")]
    public void Render_version_2_indoor_maps_prompt_regenerate_for_version_3(string map)
    {
        var root = Path.Combine(_root, "v2_prompt_" + map);
        var dir = Path.Combine(root, map);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{map}_topdown_8192_registration.json"), Reg(map));
        File.WriteAllText(Path.Combine(dir, $"{map}_tiles.json"),
            $@"{{""format"":""tarkov-overlay-tiles"",""version"":1,""render_version"":2,""map"":""{map}"",""tile_size"":512,""layers"":{{}}}}");
        Assert.Equal(2, MapGeneratorCatalog.RenderVersion(root, map));
        Assert.True(MapGeneratorCatalog.NeedsRegenerateHint(root, map));
    }

    [Theory]
    [InlineData("streets")]
    [InlineData("customs")]
    [InlineData("interchange")]
    [InlineData("shoreline")]
    [InlineData("woods")]
    [InlineData("factory")]
    [InlineData("labs")]
    [InlineData("the-labyrinth")]
    public void Older_indoor_and_outdoor_maps_prompt_regenerate_until_current_version(string map)
    {
        var root = Path.Combine(_root, "current_prompt_" + map);
        Assert.False(MapGeneratorCatalog.NeedsRegenerateHint(root, map));
        var dir = Path.Combine(root, map);
        Directory.CreateDirectory(dir);
        var manifest = Path.Combine(dir, $"{map}_tiles.json");
        foreach (var version in new[] { 1, 2, 3, 4, MapGeneratorCatalog.CurrentRenderVersion })
        {
            File.WriteAllText(manifest, System.Text.Json.JsonSerializer.Serialize(new
            {
                format = "tarkov-overlay-tiles", version = 1, render_version = version, map
            }));
            Assert.Equal(version, MapGeneratorCatalog.RenderVersion(root, map));
            Assert.Equal(version < MapGeneratorCatalog.CurrentRenderVersion, MapGeneratorCatalog.NeedsRegenerateHint(root, map));
        }
    }

    [Theory]
    [InlineData("ground-zero-21")]
    [InlineData("sandbox_high")]
    [InlineData("Ground Zero 21+")]
    public void Ground_zero_21_variants_reuse_groundzero_local_map(string name)
    {
        Assert.Equal("groundzero", LocalMapDiscovery.Canonical(name));
        Assert.Equal("groundzero", MapGeneratorCatalog.Find(name)?.Id);
    }

    private static void AssertPoint(MapPoint expected, MapPoint actual)
    {
        Assert.Equal(expected.X, actual.X, 5);
        Assert.Equal(expected.Y, actual.Y, 5);
    }

    private static void AssertRect(MapRect expected, MapRect actual)
    {
        Assert.Equal(expected.X, actual.X, 5);
        Assert.Equal(expected.Y, actual.Y, 5);
        Assert.Equal(expected.Width, actual.Width, 5);
        Assert.Equal(expected.Height, actual.Height, 5);
    }
}
