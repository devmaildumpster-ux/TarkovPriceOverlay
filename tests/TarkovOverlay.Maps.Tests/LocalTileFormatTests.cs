using System.Buffers.Binary;
using System.Text.Json.Nodes;
using TarkovOverlay.Maps.Local;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class LocalTileFormatTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-tile-format-" + Guid.NewGuid().ToString("N"));
    private string Dir => Path.Combine(_root, "labs");
    private static readonly LocalMapRegistration Reg = new("labs", 8192, 8192, -100, 100, -100, 100);

    public LocalTileFormatTests()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "labs_topdown_8192_registration.json"),
            """{ "map": "labs", "width": 8192, "height": 8192, "world_bounds": { "min_x": -100, "max_x": 100, "min_z": -100, "max_z": 100 } }""");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void Png(string name, int w, int h)
    {
        var b = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(b, 0);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8, 4), 13);
        "IHDR"u8.CopyTo(b.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16, 4), w);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20, 4), h);
        File.WriteAllBytes(Path.Combine(Dir, name), b);
    }

    private void Jpeg(string name, int w, int h, byte sof = 0xC0)
    {
        // SOI, APP0 segment, DHT segment, start of frame, EOI.
        var b = new byte[]
        {
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00,
            0xFF, 0xC4, 0x00, 0x02,
            0xFF, sof, 0x00, 0x0B, 0x08, 0, 0, 0, 0, 0x01, 0x01, 0x11, 0x00,
            0xFF, 0xD9
        };
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(17, 2), (ushort)h);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(19, 2), (ushort)w);
        File.WriteAllBytes(Path.Combine(Dir, name), b);
    }

    private JsonObject Manifest(bool jpeg)
    {
        var ext = jpeg ? "jpg" : "png";
        if (jpeg) Jpeg("labs_overview2k.jpg", 2048, 2048);
        else Png("labs_overview2k.png", 2048, 2048);
        var m = JsonNode.Parse($$"""
            { "format": "tarkov-overlay-tiles", "version": 1, "map": "labs", "tile_size": 512,
              "overview": { "file": "labs_overview2k.{{ext}}", "width": 2048, "height": 2048 },
              "layers": {
                "surface": { "transparent": false, "levels": [ { "level": 0, "size": 4096, "tiles": ["1_2"] } ] },
                "floor_1": { "transparent": true, "levels": [ { "level": 0, "size": 4096, "tiles": ["3_4"] } ] }
              } }
            """)!.AsObject();
        if (jpeg)
        {
            m["layers"]!["surface"]!["ext"] = "jpg";
            m["layers"]!["floor_1"]!["ext"] = "png";
        }
        return m;
    }

    private LocalTilePyramid Parse(JsonObject m) => LocalTilePyramid.Parse(m.ToJsonString(), Path.GetFullPath(Dir), Reg);

    [Fact]
    public void Parses_per_layer_jpeg_and_png_extensions()
    {
        var p = Parse(Manifest(jpeg: true));
        Assert.Equal("jpg", p.Layer("surface")!.Ext);
        Assert.False(p.Layer("surface")!.Transparent);
        Assert.Equal("png", p.Layer("floor_1")!.Ext);
        Assert.True(p.Layer("floor_1")!.Transparent);
        Assert.Equal(Path.Combine(Path.GetFullPath(Dir), "labs_overview2k.jpg"), p.OverviewFile);
    }

    [Fact]
    public void Legacy_manifest_without_ext_defaults_to_png()
    {
        var p = Parse(Manifest(jpeg: false));
        Assert.All(p.Layers.Values, l => Assert.Equal("png", l.Ext));
        Assert.Equal(Path.Combine(Path.GetFullPath(Dir), "tiles", "surface", "z0", "1_2.png"), p.TilePath("surface", 0, 1, 2));
        Assert.Equal(Path.Combine("tiles", "floor_1", "z0", "3_4.png"), p.TileRelativePath("floor_1", 0, 3, 4));
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    public void Resolves_relative_and_full_tile_paths_for_each_extension(string ext)
    {
        var m = Manifest(jpeg: true);
        m["layers"]!["surface"]!["ext"] = ext;
        var p = Parse(m);
        var rel = Path.Combine("tiles", "surface", "z0", "1_2." + ext);
        Assert.Equal(rel, p.TileRelativePath("surface", 0, 1, 2));
        Assert.Equal(Path.Combine(Path.GetFullPath(Dir), rel), p.TilePath("surface", 0, 1, 2));
        Assert.Equal(Path.Combine("tiles", "floor_1", "z0", "3_4.png"), p.TileRelativePath("floor_1", 0, 3, 4));
    }

    [Theory]
    [InlineData("\"../../x\"")]
    [InlineData("\"webp\"")]
    [InlineData("12")]
    [InlineData("null")]
    public void Rejects_unsupported_tile_extensions(string value)
    {
        var m = Manifest(jpeg: true);
        m["layers"]!["surface"]!["ext"] = JsonNode.Parse(value);
        Assert.Throws<FormatException>(() => Parse(m));
    }

    [Theory]
    [InlineData(0xC0)]
    [InlineData(0xC2)]
    public void Discovers_jpeg_surface_with_tiles_and_as_fallback(int sof)
    {
        Jpeg("labs_topdown_8192.jpg", 8192, 8192, (byte)sof);
        var manifest = Path.Combine(Dir, "labs_tiles.json");
        File.WriteAllText(manifest, Manifest(jpeg: true).ToJsonString());

        var m = LocalMapDiscovery.TryLoad(Dir, "labs", _root, Array.Empty<string>());
        Assert.NotNull(m);
        Assert.Equal(Path.Combine(Dir, "labs_topdown_8192.jpg"), m!.SurfaceFile);
        Assert.NotNull(m.Tiles);
        Assert.Contains("labs", LocalMapDiscovery.Detect(_root, Array.Empty<string>()).Maps);

        File.WriteAllText(manifest, "{ broken");
        var fallback = LocalMapDiscovery.TryLoad(Dir, "labs", _root, Array.Empty<string>());
        Assert.NotNull(fallback);
        Assert.Null(fallback!.Tiles);
        Assert.Equal(Path.Combine(Dir, "labs_topdown_8192.jpg"), fallback.SurfaceFile);
    }

    [Fact]
    public void Rejects_invalid_or_mismatched_jpeg_surface()
    {
        var file = Path.Combine(Dir, "labs_topdown_8192.jpg");
        Jpeg("labs_topdown_8192.jpg", 4096, 4096);
        Assert.Null(LocalMapDiscovery.TryLoad(Dir, "labs", _root, Array.Empty<string>()));
        File.WriteAllBytes(file, new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x0B });
        Assert.Null(LocalMapDiscovery.JpegSize(file));
        Assert.Null(LocalMapDiscovery.TryLoad(Dir, "labs", _root, Array.Empty<string>()));

        Png("labs_topdown_8192.png", 8192, 8192);
        var legacy = LocalMapDiscovery.TryLoad(Dir, "labs", _root, Array.Empty<string>());
        Assert.NotNull(legacy);
        Assert.Equal(Path.Combine(Dir, "labs_topdown_8192.png"), legacy!.SurfaceFile);
    }
}
