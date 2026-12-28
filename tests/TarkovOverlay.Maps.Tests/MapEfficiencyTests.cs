using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using TarkovOverlay.Maps.Local;
using TarkovOverlay.Maps.Local.Generator;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>
/// Tests for tiles-only map discovery (no 8K surface / 4K floor PNGs), mixed per-tile JPG/PNG floor layers,
/// and terrain height preservation after extraction cache cleanup.
/// </summary>
public class MapEfficiencyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-eff-" + Guid.NewGuid().ToString("N"));
    private static readonly string[] NoDefaults = Array.Empty<string>();

    public MapEfficiencyTests() => Directory.CreateDirectory(_root);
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
            0xFF, 0xC0, 0x00, 0x0B, 0x08, 0, 0, 0, 0, 0x01, 0x01, 0x11, 0x00,
            0xFF, 0xD9
        };
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(13, 2), (ushort)h);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(15, 2), (ushort)w);
        File.WriteAllBytes(file, b);
    }

    private static void WriteFloat32Npy(string file, float[,] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        int rows = data.GetLength(0), cols = data.GetLength(1);
        var header = $"{{'descr': '<f4', 'fortran_order': False, 'shape': ({rows}, {cols}), }}";
        int pad = 16 - (10 + header.Length + 1) % 16;
        if (pad == 16) pad = 0;
        var hdrBytes = Encoding.ASCII.GetBytes(header + new string(' ', pad) + "\n");
        using var fs = File.Create(file);
        using var bw = new BinaryWriter(fs);
        bw.Write(new byte[] { 0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0 });
        bw.Write((ushort)hdrBytes.Length);
        bw.Write(hdrBytes);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                bw.Write(data[r, c]);
    }

    private string CreateTilesOnlyMap(string map, bool withTerrainInCache = false)
    {
        var dir = Path.Combine(_root, "out", map);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{map}_topdown_8192_registration.json"),
            $$"""
            { "map": "{{map}}", "width": 8192, "height": 8192,
              "world_bounds": { "min_x": -500, "max_x": 500, "min_z": -500, "max_z": 500 } }
            """);
        WriteJpeg(Path.Combine(dir, $"{map}_topdown_overview2k.jpg"), 2048, 2048);
        WritePng(Path.Combine(dir, "tiles", "underground", "overview.png"), 400, 300);
        WritePng(Path.Combine(dir, "tiles", "floor_1", "overview.png"), 600, 500);

        File.WriteAllText(Path.Combine(dir, $"{map}_topdown_layers.json"),
            $$"""
            { "map": "{{map}}", "width": 8192, "height": 8192,
              "world_bounds": { "min_x": -500, "max_x": 500, "min_z": -500, "max_z": 500 },
              "layers": [
                { "id": "surface", "name": "Surface", "file": "{{map}}_topdown_overview2k.jpg", "mode": "surface", "pixel_rect": [0, 0, 8192, 8192], "player_y_min": -999, "player_y_max": 999 },
                { "id": "underground", "name": "Underground", "file": "tiles/underground/overview.png", "mode": "terrain_rel", "clip_y_min": -45, "clip_y_max": -0.75, "player_y_min": -45, "player_y_max": -1.2, "pixel_rect": [1000, 1200, 1600, 1200], "footprints": [[10, 20, 50, 60]] },
                { "id": "floor_1", "name": "Interior Floor 1", "file": "tiles/floor_1/overview.png", "mode": "terrain_rel", "clip_y_min": 0.05, "clip_y_max": 2.65, "player_y_min": -0.8, "player_y_max": 2.7, "pixel_rect": [2000, 2200, 2400, 2000], "footprints": [[100, 120, 200, 220]] }
              ] }
            """);

        File.WriteAllText(Path.Combine(dir, $"{map}_tiles.json"),
            $$"""
            { "format": "tarkov-overlay-tiles", "version": 1, "map": "{{map}}", "tile_size": 512,
              "overview": { "file": "{{map}}_topdown_overview2k.jpg", "width": 2048, "height": 2048 },
              "registration": { "file": "{{map}}_topdown_8192_registration.json", "width": 8192, "height": 8192 },
              "world_bounds": { "min_x": -500, "max_x": 500, "min_z": -500, "max_z": 500 },
              "layers": {
                "surface": { "transparent": false, "ext": "jpg", "levels": [
                  { "level": 0, "size": 4096, "cols": 8, "rows": 8, "pixels_per_meter": 4.096, "tiles": ["0_0", "1_1"] }
                ] },
                "underground": { "transparent": true, "ext": "png", "overview": "tiles/underground/overview.png", "pixel_rect": [1000, 1200, 1600, 1200], "levels": [
                  { "level": 0, "size": 4096, "cols": 8, "rows": 8, "pixels_per_meter": 4.096, "tiles": ["2_2", "2_3", "3_2"], "jpg_tiles": ["2_2", "99_99", "bad"] }
                ] },
                "floor_1": { "transparent": true, "ext": "png", "overview": "tiles/floor_1/overview.png", "pixel_rect": [2000, 2200, 2400, 2000], "levels": [
                  { "level": 0, "size": 4096, "cols": 8, "rows": 8, "pixels_per_meter": 4.096, "tiles": ["4_4", "4_5"], "jpg_tiles": ["4_4"] }
                ] }
              } }
            """);

        if (withTerrainInCache)
        {
            var cache = Path.Combine(_root, "cache", map);
            Directory.CreateDirectory(cache);
            File.WriteAllText(Path.Combine(cache, "scene.json"),
                $$"""
                { "map": "{{map}}", "terrains": [
                  { "pos": [-500, 0, -500], "size": [1000, 100, 1000], "height_npy": "terrain_0_h.npy" }
                ] }
                """);
            WriteFloat32Npy(Path.Combine(cache, "terrain_0_h.npy"), new float[,] { { 12.5f, 12.5f }, { 12.5f, 12.5f } });
            File.WriteAllText(Path.Combine(cache, "mesh_0.bin"), "big 3d mesh cache");
        }
        return dir;
    }

    [Fact]
    public void Discovers_tiles_only_map_and_floor_layers_without_legacy_8k_or_4k_renders()
    {
        var dir = CreateTilesOnlyMap("woods");
        var outRoot = Path.Combine(_root, "out");

        // Verify no legacy files exist at all.
        Assert.False(File.Exists(Path.Combine(dir, "woods_topdown_8192.png")));
        Assert.False(File.Exists(Path.Combine(dir, "woods_topdown_8192.jpg")));
        Assert.False(File.Exists(Path.Combine(dir, "woods_topdown_layer_underground.png")));
        Assert.False(File.Exists(Path.Combine(dir, "woods_topdown_layers_preview.png")));

        var detected = LocalMapDiscovery.Detect(outRoot, NoDefaults);
        Assert.Contains("woods", detected.Maps);

        var m = LocalMapDiscovery.TryLoad(dir, "woods", outRoot, NoDefaults);
        Assert.NotNull(m);
        Assert.NotNull(m!.Tiles);
        Assert.Equal(Path.Combine(Path.GetFullPath(dir), "woods_topdown_overview2k.jpg"), m.SurfaceFile);
        Assert.Equal(3, m.Layers.Count);
        Assert.Equal(new[] { "surface", "underground", "floor_1" }, m.Layers.Select(l => l.Id));

        var ug = m.Layers.Single(l => l.Id == "underground");
        Assert.Equal(Path.Combine(Path.GetFullPath(dir), "tiles", "underground", "overview.png"), ug.File);
        Assert.Equal(-45.0, ug.ClipYMin);
        Assert.Equal(-0.75, ug.ClipYMax);
        Assert.Single(ug.Footprints);

        // Broken manifest with no legacy 8K surface must fail discovery cleanly.
        File.WriteAllText(Path.Combine(dir, "woods_tiles.json"), "{ invalid");
        Assert.Null(LocalMapDiscovery.TryLoad(dir, "woods", outRoot, NoDefaults));
    }

    [Fact]
    public void Resolves_mixed_per_tile_jpg_and_png_on_transparent_floor_layers()
    {
        var dir = CreateTilesOnlyMap("woods");
        var m = LocalMapDiscovery.TryLoad(dir, "woods", Path.Combine(_root, "out"), NoDefaults)!;
        var pyr = m.Tiles!;

        var ugLevel = pyr.Layer("underground")!.Levels[0];
        Assert.True(ugLevel.IsJpg(2, 2));
        Assert.False(ugLevel.IsJpg(2, 3));
        Assert.False(ugLevel.IsJpg(99, 99)); // out-of-bounds entry dropped

        Assert.Equal("jpg", pyr.TileExtension("underground", 0, 2, 2));
        Assert.Equal("png", pyr.TileExtension("underground", 0, 2, 3));
        Assert.Equal(Path.Combine("tiles", "underground", "z0", "2_2.jpg"), pyr.TileRelativePath("underground", 0, 2, 2));
        Assert.Equal(Path.Combine("tiles", "underground", "z0", "2_3.png"), pyr.TileRelativePath("underground", 0, 2, 3));
        Assert.Equal(Path.Combine(Path.GetFullPath(dir), "tiles", "floor_1", "z0", "4_4.jpg"), pyr.TilePath("floor_1", 0, 4, 4));
        Assert.Equal(Path.Combine(Path.GetFullPath(dir), "tiles", "floor_1", "z0", "4_5.png"), pyr.TilePath("floor_1", 0, 4, 5));

        // Pure-JPG surface layer still resolves to .jpg without jpg_tiles.
        Assert.Equal("jpg", pyr.TileExtension("surface", 0, 0, 0));
        Assert.Null(pyr.Layer("surface")!.Levels[0].JpgTiles);
    }

    [Fact]
    public void Preserves_terrain_height_files_and_loads_them_after_cache_deletion()
    {
        var dir = CreateTilesOnlyMap("woods", withTerrainInCache: true);
        var cache = Path.Combine(_root, "cache", "woods");
        var outRoot = Path.Combine(_root, "out");

        int copied = MapGeneratorRunner.PreserveTerrainFiles(cache, dir);
        Assert.Equal(1, copied);
        Assert.True(File.Exists(Path.Combine(dir, "terrain", "scene.json")));
        Assert.True(File.Exists(Path.Combine(dir, "terrain", "terrain_0_h.npy")));
        Assert.False(File.Exists(Path.Combine(dir, "terrain", "mesh_0.bin")));

        // Delete the extraction cache completely — terrain must still load from <mapOutDir>/terrain/.
        Directory.Delete(cache, recursive: true);
        Assert.False(Directory.Exists(cache));

        var m = LocalMapDiscovery.TryLoad(dir, "woods", outRoot, NoDefaults);
        Assert.NotNull(m);
        Assert.Null(m!.Warning);
        Assert.NotNull(m.Terrain);
        Assert.Equal(12.5, m.Terrain!.HeightAt(0, 0)!.Value, 3);
    }

    [Fact]
    public void PreserveTerrainFiles_is_noop_for_indoor_maps_without_terrain()
    {
        var cache = Path.Combine(_root, "cache", "labs");
        var dir = Path.Combine(_root, "out", "labs");
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(cache, "scene.json"), """{ "map": "labs", "terrains": [] }""");

        Assert.Equal(0, MapGeneratorRunner.PreserveTerrainFiles(cache, dir));
        Assert.False(Directory.Exists(Path.Combine(dir, "terrain")));
    }
}
