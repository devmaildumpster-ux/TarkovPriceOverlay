using System.Buffers.Binary;
using System.Text;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Local;
using TarkovOverlay.Maps.Settings;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>Local rendered maps: registration math, floor selection from (x, y, z), folder discovery and fallback.</summary>
public class LocalMapTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-localmaps-" + Guid.NewGuid().ToString("N"));
    public LocalMapTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    // Synthetic data only: tiny placeholder PNGs, never game renders.
    private static void WritePng(string file, int w, int h)
    {
        var b = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(b, 0);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8, 4), 13);
        "IHDR"u8.CopyTo(b.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16, 4), w);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20, 4), h);
        File.WriteAllBytes(file, b);
    }

    private static string Reg(string map, int w = 8192, int h = 8192, double minX = -100, double maxX = 300, double minZ = -50, double maxZ = 350) =>
        $$"""
        { "map": "{{map}}", "width": {{w}}, "height": {{h}},
          "world_bounds": { "min_x": {{minX}}, "max_x": {{maxX}}, "min_z": {{minZ}}, "max_z": {{maxZ}} },
          "orientation": { "north": "-Z (top, py=0)", "west": "+X (left, px=0)" } }
        """;

    private static string Layer(string id, string mode, string file, double yMin, double yMax, string footprints, double? clipMin = null, double? clipMax = null) =>
        $$"""
        { "id": "{{id}}", "name": "{{id}}", "file": "{{file}}", "mode": "{{mode}}",
          "pixel_rect": [10, 20, 4000, 3000], "player_y_min": {{yMin}}, "player_y_max": {{yMax}},
          {{(clipMin is { } a ? $"\"clip_y_min\": {a}," : "")}} {{(clipMax is { } b ? $"\"clip_y_max\": {b}," : "")}}
          "footprints": {{footprints}} }
        """;

    private string MakeMap(string parent, string map, string? layersJson = null, bool subFolder = true, string regMap = "")
    {
        var dir = subFolder ? Path.Combine(parent, map) : parent;
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{map}_topdown_8192_registration.json"), Reg(regMap == "" ? map : regMap));
        WritePng(Path.Combine(dir, $"{map}_topdown_8192.png"), 8192, 8192);
        if (layersJson != null) File.WriteAllText(Path.Combine(dir, $"{map}_topdown_layers.json"), layersJson);
        return dir;
    }

    private static string LayersDoc(string map, params string[] layers) =>
        $$"""
        { "map": "{{map}}", "width": 8192, "height": 8192,
          "world_bounds": { "min_x": -100, "max_x": 300, "min_z": -50, "max_z": 350 },
          "layers": [ { "id": "surface", "name": "Surface", "file": "{{map}}_topdown_8192.png", "mode": "surface",
                        "pixel_rect": [0, 0, 8192, 8192], "player_y_min": -999, "player_y_max": 999, "footprints": [] }
                      {{(layers.Length > 0 ? "," : "")}} {{string.Join(",", layers)}} ] }
        """;

    private static readonly string[] NoDefaults = Array.Empty<string>();

    // ---------------- registration ----------------
    [Fact]
    public void Registration_maps_world_to_pixels_with_north_up_and_west_left()
    {
        var r = LocalMapRegistration.Parse(Reg("woods"));
        Assert.Equal(new MapPoint(0, 0), r.ToPixel(300, -50));       // north-west corner
        Assert.Equal(new MapPoint(8192, 8192), r.ToPixel(-100, 350)); // south-east corner
        Assert.Equal(new MapPoint(4096, 4096), r.ToPixel(100, 150));
        // +X is west = left: moving east (+X) moves left on the image; moving north (-Z) moves up.
        Assert.True(r.ToPixel(150, 0).X < r.ToPixel(50, 0).X);
        Assert.True(r.ToPixel(0, -10).Y < r.ToPixel(0, 10).Y);
    }

    [Theory]
    [InlineData(-100, -50)]
    [InlineData(300, 350)]
    [InlineData(12.5, 77.25)]
    [InlineData(-37.2, 301.9)]
    public void Registration_round_trips_world_and_pixels(double x, double z)
    {
        var r = LocalMapRegistration.Parse(Reg("customs", 8192, 4096));
        var (bx, bz) = r.ToWorld(r.ToPixel(x, z));
        Assert.Equal(x, bx, 6);
        Assert.Equal(z, bz, 6);
    }

    [Fact]
    public void Local_definition_projection_matches_registration_in_logical_units()
    {
        var dir = MakeMap(_root, "woods");
        var local = LocalMapDiscovery.TryLoad(dir, "woods")!;
        var def = local.CreateDefinition(null, "woods");
        var r = local.Registration;
        foreach (var (x, z) in new[] { (-100.0, -50.0), (300.0, 350.0), (42.0, 17.0), (-80.5, 333.3) })
        {
            var px = r.ToPixel(x, z);
            var m = def.Projection.ToMap(x, z);
            Assert.Equal(px.X * r.Unit, m.X, 6);
            Assert.Equal(px.Y * r.Unit, m.Y, 6);
        }
        // The surface picture covers exactly the bounds rectangle, so markers land on the rendered pixels.
        var placed = r.Place(new MapRect(0, 0, r.Width, r.Height));
        var b = def.BoundsRect;
        Assert.Equal(b.X, placed.X, 6); Assert.Equal(b.Y, placed.Y, 6);
        Assert.Equal(b.Width, placed.Width, 6); Assert.Equal(b.Height, placed.Height, 6);
        // Unity yaw 180 faces -Z (north = up on screen = 0°); yaw 0 faces +Z (south = 180°); yaw 270 faces -X (east = 90°); yaw 90 faces +X (west = 270°).
        Assert.Equal(0, def.Projection.ScreenHeading(0, 0, 180), 6);
        Assert.Equal(180, def.Projection.ScreenHeading(0, 0, 0), 6);
        Assert.Equal(90, def.Projection.ScreenHeading(0, 0, 270), 6);
        Assert.Equal(270, def.Projection.ScreenHeading(0, 0, 90), 6);
        Assert.Equal(180, TarkovOverlay.Maps.Compass.CompassMath.MapNorthYaw(def.Projection), 6);
    }

    [Fact]
    public void Local_definition_keeps_standard_key_labels_and_alternates()
    {
        var defs = MapDataService.LoadFallbackDefinitions();
        var std = MapDefinitionParser.Resolve(defs, "night-factory")!;
        var dir = MakeMap(_root, "factory");
        var def = LocalMapDiscovery.TryLoad(dir, "factory")!.CreateDefinition(std, "night-factory");
        Assert.Equal(std.Key, def.Key);
        Assert.Equal(std.Labels.Count, def.Labels.Count);
        Assert.True(def.Matches("night-factory"));
        Assert.NotNull(def.Local);
    }

    [Fact]
    public void Registration_rejects_other_orientations_and_bad_sizes()
    {
        Assert.Throws<FormatException>(() => LocalMapRegistration.Parse(Reg("woods").Replace("-Z (top, py=0)", "+Z (top)")));
        Assert.Throws<FormatException>(() => LocalMapRegistration.Parse(Reg("woods", 20000, 20000)));
        Assert.Throws<FormatException>(() => LocalMapRegistration.Parse(Reg("woods", 100, 100, 5, 5)));
    }

    // ---------------- floor selection ----------------
    private LocalMap TerrainMap(bool withTerrain, float terrainHeight = 10)
    {
        var layers = LayersDoc("woods",
            Layer("underground", "terrain_rel", "woods_topdown_layer_underground.png", -45, -1.2, "[[0, 0, 50, 50]]", -45, -0.75),
            Layer("floor_1", "terrain_rel", "woods_topdown_layer_floor_1.png", -0.8, 2.7, "[[0, 0, 50, 50], [100, 100, 120, 130]]", 0.05, 2.65),
            Layer("floor_2", "terrain_rel", "woods_topdown_layer_floor_2.png", 2.7, 5.9, "[[0, 0, 50, 50]]", 2.85, 5.85),
            Layer("floor_3", "terrain_rel", "woods_topdown_layer_floor_3.png", 5.9, 9.5, "[[0, 0, 50, 50]]", 6.05, 9.25));
        var dir = MakeMap(_root, "woods", layers);
        foreach (var id in new[] { "underground", "floor_1", "floor_2", "floor_3" })
            WritePng(Path.Combine(dir, $"woods_topdown_layer_{id}.png"), 2000, 1500);
        if (withTerrain)
        {
            var cache = Path.Combine(_root, "cache", "woods");
            Directory.CreateDirectory(cache);
            WriteTerrain(cache, terrainHeight);
        }
        return LocalMapDiscovery.TryLoad(dir, "woods", _root, NoDefaults)!;
    }

    private static void WriteTerrain(string cache, float height)
    {
        File.WriteAllText(Path.Combine(cache, "scene.json"),
            """{ "map": "woods", "terrains": [ { "pos": [-1000, 0, -1000], "size": [2000, 100, 2000], "height_npy": "t.npy" } ] }""");
        const int n = 4;
        var header = "{'descr': '<f4', 'fortran_order': False, 'shape': (4, 4), }";
        int pad = 64 - ((10 + header.Length + 1) % 64);
        header = header + new string(' ', pad) + "\n";
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0 });
        ms.WriteByte((byte)(header.Length & 0xff)); ms.WriteByte((byte)(header.Length >> 8));
        ms.Write(Encoding.ASCII.GetBytes(header));
        for (int i = 0; i < n * n; i++) ms.Write(BitConverter.GetBytes(height));
        File.WriteAllBytes(Path.Combine(cache, "t.npy"), ms.ToArray());
    }

    [Fact]
    public void Terrain_relative_floors_use_height_above_terrain()
    {
        var m = TerrainMap(withTerrain: true, terrainHeight: 10);
        Assert.NotNull(m.Terrain);
        Assert.Equal(10, m.Terrain!.HeightAt(20, 20)!.Value, 3);
        Assert.Equal("floor_1", m.Select(new Vec3(20, 11.0, 20)).Id);      // 1 m above terrain
        Assert.Equal("floor_2", m.Select(new Vec3(20, 14.0, 20)).Id);      // 4 m above terrain
        Assert.Equal("floor_3", m.Select(new Vec3(20, 17.0, 20)).Id);      // 7 m above terrain
        Assert.Equal("underground", m.Select(new Vec3(20, 5.0, 20)).Id);   // 5 m below terrain
        Assert.Equal("surface", m.Select(new Vec3(20, 30.0, 20)).Id);      // roof / too high
        Assert.Equal("floor_1", m.Select(new Vec3(110, 11.5, 115)).Id);    // second footprint
    }

    [Fact]
    public void Outside_every_footprint_is_surface_even_at_floor_height()
    {
        var m = TerrainMap(withTerrain: true);
        Assert.Equal("surface", m.Select(new Vec3(200, 11.0, 200)).Id);
        Assert.Equal("surface", m.Select(new Vec3(-50, 5.0, 300)).Id);
    }

    [Fact]
    public void Without_terrain_heights_auto_floors_fall_back_to_surface_but_manual_choice_works()
    {
        var m = TerrainMap(withTerrain: false);
        Assert.Null(m.Terrain);
        Assert.NotNull(m.Warning);
        Assert.Equal("surface", m.Select(new Vec3(20, 1.0, 20)).Id);
        Assert.Equal("floor_2", m.Shown("floor_2", null, AutoLayerMode.All).Id);
    }

    [Fact]
    public void Absolute_floors_use_world_height_and_prefer_the_upper_floor_in_overlaps()
    {
        var layers = LayersDoc("factory",
            Layer("floor_1", "abs_y", "factory_topdown_layer_floor_1.png", -5.3, 3.2, "[[-20, -20, 20, 20]]"),
            Layer("floor_2", "abs_y", "factory_topdown_layer_floor_2.png", 2.7, 6.2, "[[-20, -20, 20, 20]]"),
            Layer("floor_3", "abs_y", "factory_topdown_layer_floor_3.png", 5.7, 9.0, "[[-20, -20, 20, 20]]"));
        var dir = MakeMap(_root, "factory", layers);
        foreach (var id in new[] { "floor_1", "floor_2", "floor_3" }) WritePng(Path.Combine(dir, $"factory_topdown_layer_{id}.png"), 100, 100);
        var m = LocalMapDiscovery.TryLoad(dir, "factory", _root, NoDefaults)!;
        Assert.False(m.NeedsTerrain);
        Assert.Equal("floor_1", m.Select(new Vec3(0, 0, 0)).Id);
        Assert.Equal("floor_2", m.Select(new Vec3(0, 4.0, 0)).Id);
        Assert.Equal("floor_3", m.Select(new Vec3(0, 7.0, 0)).Id);
        Assert.Equal("floor_2", m.Select(new Vec3(0, 3.0, 0)).Id); // overlap 2.7..3.2: upper floor
        // Indoor maps (Factory) never fall back to the roof surface: above the top floor stays on the highest floor,
        // outside fragmented footprint boxes still picks the matching floor, and legacy roof Surface is hidden from Choices.
        Assert.Equal("floor_3", m.Select(new Vec3(0, 20, 0)).Id);
        Assert.Equal("floor_2", m.Select(new Vec3(60, 4.0, 60)).Id);
        Assert.Equal(new[] { "Auto", "1F", "2F", "3F" }, m.Choices().Select(c => c.Name).ToArray());
        Assert.Equal("auto", m.Choices()[0].LocalId);
    }

    [Fact]
    public void Auto_modes_and_manual_choices()
    {
        var m = TerrainMap(withTerrain: true);
        var inside2 = new Vec3(20, 14.0, 20);
        var below = new Vec3(20, 5.0, 20);
        Assert.Equal("floor_2", m.Shown("auto", inside2, AutoLayerMode.All).Id);
        Assert.Equal("surface", m.Shown("auto", inside2, AutoLayerMode.Underground).Id); // upper floors count as surface
        Assert.Equal("underground", m.Shown("auto", below, AutoLayerMode.Underground).Id);
        Assert.Equal("surface", m.Shown("auto", inside2, AutoLayerMode.Off).Id);
        Assert.Equal("surface", m.Shown("auto", null, AutoLayerMode.All).Id);
        Assert.Equal("surface", m.Shown("surface", below, AutoLayerMode.All).Id);
        Assert.Equal("floor_3", m.Shown("floor_3", below, AutoLayerMode.All).Id);
        Assert.Equal("surface", m.Shown("no_such_floor", below, AutoLayerMode.All).Id);
        Assert.Equal("surface", m.Select(new Vec3(double.NaN, 1, 1)).Id);
        var names = m.Choices().Select(c => c.Name).ToArray();
        Assert.Equal(new[] { "Auto", "Surface", "Underground", "1F", "2F", "3F" }, names);
    }

    [Fact]
    public void Broken_floor_layer_is_skipped_and_others_still_load()
    {
        var layers = LayersDoc("woods",
            Layer("floor_1", "terrain_rel", "missing.png", -0.8, 2.7, "[[0, 0, 50, 50]]"),
            Layer("floor_2", "terrain_rel", "../escape.png", 2.7, 5.9, "[[0, 0, 50, 50]]"));
        var dir = MakeMap(_root, "woods", layers);
        var m = LocalMapDiscovery.TryLoad(dir, "woods", _root, NoDefaults)!;
        Assert.Single(m.Layers);
        Assert.NotNull(m.Warning);
    }

    // ---------------- discovery and fallback ----------------
    [Fact]
    public void Finds_maps_in_subfolders_or_directly_in_the_root()
    {
        var a = Path.Combine(_root, "a");
        MakeMap(a, "woods");
        var b = Path.Combine(_root, "b");
        MakeMap(b, "customs", subFolder: false);
        Assert.Equal("woods", LocalMapDiscovery.Find(a, null, "woods", NoDefaults)!.Registration.Map);
        Assert.Equal("customs", LocalMapDiscovery.Find(b, null, "customs", NoDefaults)!.Registration.Map);
        var (root, maps) = LocalMapDiscovery.Detect(a, NoDefaults);
        Assert.Equal(Path.GetFullPath(a), root);
        Assert.Equal(new[] { "woods" }, maps.ToArray());
    }

    [Fact]
    public void Default_roots_are_generic_and_contain_no_user_name_literal()
    {
        var roots = LocalMapDiscovery.DefaultRoots();
        Assert.Contains(roots, r => r.EndsWith(Path.Combine("tarkov-mapgen-runner", "local-runner", "out")));
        Assert.Contains(roots, r => r.EndsWith(Path.Combine("TarkovPriceOverlay", "local-maps")));
        Assert.All(roots, r => Assert.True(Path.IsPathRooted(r)));
    }

    [Fact]
    public void Configured_folder_wins_over_defaults_and_variants_share_a_map()
    {
        var defaults = Path.Combine(_root, "defaults");
        MakeMap(defaults, "factory", regMap: "factory");
        var custom = Path.Combine(_root, "custom");
        MakeMap(custom, "factory", regMap: "factory");
        var defs = MapDataService.LoadFallbackDefinitions();
        var std = MapDefinitionParser.Resolve(defs, "night-factory");
        var found = LocalMapDiscovery.Find(custom, std, "night-factory", new[] { defaults })!;
        Assert.StartsWith(Path.GetFullPath(custom), found.Directory);
        var fromDefault = LocalMapDiscovery.Find(null, std, "night-factory", new[] { defaults })!;
        Assert.StartsWith(Path.GetFullPath(defaults), fromDefault.Directory);
        Assert.Equal("the-lab", LocalMapDiscovery.Find(null, MapDefinitionParser.Resolve(defs, "the-lab"), "the-lab", NoDefaults)?.Registration.Map ?? "the-lab");
    }

    [Fact]
    public void Falls_back_to_the_standard_map_when_missing_disabled_or_invalid()
    {
        var defs = MapDataService.LoadFallbackDefinitions();
        var std = MapDefinitionParser.Resolve(defs, "woods")!;
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);
        var s = new MapSettings { LocalMapsPath = empty };
        Assert.Same(std, LocalMapDiscovery.Resolve(s, std, "woods", NoDefaults));

        var have = Path.Combine(_root, "have");
        MakeMap(have, "woods");
        s.LocalMapsPath = have;
        var local = LocalMapDiscovery.Resolve(s, std, "woods", NoDefaults)!;
        Assert.NotNull(local.Local);
        Assert.Equal(std.Key, local.Key);

        s.PreferLocalMaps = false;
        Assert.Same(std, LocalMapDiscovery.Resolve(s, std, "woods", NoDefaults));

        // A map that has no local render keeps the standard drawing.
        s.PreferLocalMaps = true;
        var customs = MapDefinitionParser.Resolve(defs, "customs")!;
        Assert.Same(customs, LocalMapDiscovery.Resolve(s, customs, "customs", NoDefaults));

        // Corrupt registration: ignored, standard map.
        File.WriteAllText(Path.Combine(have, "woods", "woods_topdown_8192_registration.json"), "{ not json");
        Assert.Same(std, LocalMapDiscovery.Resolve(s, std, "woods", NoDefaults));

        // Surface size disagrees with the registration: ignored.
        File.WriteAllText(Path.Combine(have, "woods", "woods_topdown_8192_registration.json"), Reg("woods"));
        WritePng(Path.Combine(have, "woods", "woods_topdown_8192.png"), 4096, 4096);
        Assert.Same(std, LocalMapDiscovery.Resolve(s, std, "woods", NoDefaults));

        // Registration for another map in this folder: ignored.
        WritePng(Path.Combine(have, "woods", "woods_topdown_8192.png"), 8192, 8192);
        File.WriteAllText(Path.Combine(have, "woods", "woods_topdown_8192_registration.json"), Reg("customs"));
        Assert.Same(std, LocalMapDiscovery.Resolve(s, std, "woods", NoDefaults));

        // No standard drawing at all and nothing local: null.
        Assert.Null(LocalMapDiscovery.Resolve(s, null, "woods", NoDefaults));
    }

    [Fact]
    public void Local_map_without_a_standard_drawing_still_loads()
    {
        var have = Path.Combine(_root, "eotl");
        MakeMap(have, "endoftheline");
        var s = new MapSettings { LocalMapsPath = have };
        var def = LocalMapDiscovery.Resolve(s, null, "end-of-the-line", NoDefaults);
        Assert.NotNull(def?.Local);
        Assert.Equal("end-of-the-line", def!.Key);
    }
}
