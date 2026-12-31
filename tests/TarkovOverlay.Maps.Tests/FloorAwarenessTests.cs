using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Local;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class FloorAwarenessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-flooraware-" + Guid.NewGuid().ToString("N"));
    public FloorAwarenessTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static void WritePng(string file)
    {
        var b = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(b, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8, 4), 13);
        "IHDR"u8.CopyTo(b.AsSpan(12));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16, 4), 8192);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20, 4), 8192);
        File.WriteAllBytes(file, b);
    }

    private LocalMap LoadInterchange()
    {
        var dir = Path.Combine(_root, "interchange");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "interchange_topdown_8192_registration.json"), """
        { "map": "interchange", "width": 8192, "height": 8192,
          "world_bounds": { "min_x": -657.2, "max_x": 762.8, "min_z": -820.1, "max_z": 599.9 },
          "orientation": { "north": "-Z (top, py=0)", "west": "+X (left, px=0)" } }
        """);
        WritePng(Path.Combine(dir, "interchange_topdown_8192.png"));
        File.WriteAllText(Path.Combine(dir, "interchange_topdown_layers.json"), """
        { "map": "interchange", "width": 8192, "height": 8192,
          "world_bounds": { "min_x": -657.2, "max_x": 762.8, "min_z": -820.1, "max_z": 599.9 },
          "layers": [
            { "id": "surface", "name": "Surface", "file": "interchange_topdown_8192.png", "mode": "surface", "pixel_rect": [10,20,4000,3000], "player_y_min": -999, "player_y_max": 999, "footprints": [] },
            { "id": "underground", "name": "Underground (Garage)", "file": "interchange_topdown_8192.png", "mode": "abs_y", "pixel_rect": [10,20,4000,3000], "clip_y_min": 20.4, "clip_y_max": 24.4, "player_y_min": -5, "player_y_max": 25, "footprints": [[-200,-320,110,210]] },
            { "id": "floor_1", "name": "Floor 1 (Mall 1st)", "file": "interchange_topdown_8192.png", "mode": "abs_y", "pixel_rect": [10,20,4000,3000], "clip_y_min": 26, "clip_y_max": 30.2, "player_y_min": 25, "player_y_max": 34, "footprints": [[-200,-320,110,210]] },
            { "id": "floor_2", "name": "Floor 2 (Mall 2nd)", "file": "interchange_topdown_8192.png", "mode": "abs_y", "pixel_rect": [10,20,4000,3000], "clip_y_min": 35.5, "clip_y_max": 39.2, "player_y_min": 34, "player_y_max": 42.5, "footprints": [[-140,-300,110,80]] }
          ] }
        """);
        return LocalMapDiscovery.TryLoad(dir, "interchange")!;
    }

    [Fact]
    public void Interchange_loot_on_other_floors_is_above_or_below_not_hidden()
    {
        var map = LoadInterchange();
        Assert.NotNull(map);
        Assert.True(map.Layers.Count > 1, map.Warning + " layers=" + map.Layers.Count);
        var mall1 = new Vec3(0, 28, 0);
        var mall2 = new Vec3(0, 37, 0);
        var garage = new Vec3(0, 22, 0);
        Assert.Equal(FloorSide.Same, FloorAwareness.Compare(map, "floor_1", mall1));
        Assert.Equal(FloorSide.Above, FloorAwareness.Compare(map, "floor_1", mall2));
        Assert.Equal(FloorSide.Below, FloorAwareness.Compare(map, "floor_1", garage));
        Assert.Equal(FloorSide.Below, FloorAwareness.Compare(map, "floor_2", mall1));
        Assert.Equal(FloorSide.Above, FloorAwareness.Compare(map, "underground", mall1));
    }

    [Fact]
    public void Interchange_store_labels_show_only_on_their_floor()
    {
        var map = LoadInterchange();
        var idea = new MapLabel(-34, -235, "IDEA", 80, 0, 25, 33);
        var tech = new MapLabel(91, 54, "TECHLIGHT", 65, 0, 34, 999);
        var garage = new MapLabel(33, -222, "Garage A", 80, 0, -1000, 24);
        var outdoor = new MapLabel(-186, -318, "Power Station", 100, 0, -1, 10);
        var unknown = new MapLabel(0, 0, "Dorms", 80, 0);

        Assert.True(FloorAwareness.LabelVisible(map, "floor_1", idea));
        Assert.False(FloorAwareness.LabelVisible(map, "floor_2", idea));
        Assert.False(FloorAwareness.LabelVisible(map, "underground", idea));
        Assert.False(FloorAwareness.LabelVisible(map, "surface", idea));

        Assert.True(FloorAwareness.LabelVisible(map, "floor_2", tech));
        Assert.False(FloorAwareness.LabelVisible(map, "floor_1", tech));

        Assert.True(FloorAwareness.LabelVisible(map, "underground", garage));
        Assert.False(FloorAwareness.LabelVisible(map, "floor_1", garage));

        Assert.True(FloorAwareness.LabelVisible(map, "surface", outdoor));
        Assert.False(FloorAwareness.LabelVisible(map, "floor_1", outdoor));

        Assert.True(FloorAwareness.LabelVisible(map, "floor_2", unknown));
        Assert.True(FloorAwareness.LabelVisible(null, "floor_1", idea));
    }
}
