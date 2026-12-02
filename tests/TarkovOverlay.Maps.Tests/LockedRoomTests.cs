using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Loot;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>1.6.3: the always-on locked doors layer (key, floor, nearby tarkov.dev spawns).</summary>
public class LockedRoomTests
{
    private static readonly MapFeed Feed = BossAreaTests.Feed();
    private static MapInfo Port => Feed.ByNormalizedName("sample-port")!;
    private static LockSpot Room => Port.Locks[0];

    private static readonly Dictionary<string, (string Name, long Value)> Items = new()
    {
        ["item-ledx"] = ("LEDX", 900_000), ["item-bolts"] = ("Bolts", 20_000), ["item-gpu"] = ("GPU", 400_000),
    };
    private static string? Name(string id) => Items.TryGetValue(id, out var v) ? v.Name : null;
    private static long? Value(string id) => Items.TryGetValue(id, out var v) ? v.Value : null;
    private static readonly LockKeyInfo Key = new("Room 1 key", "flea 50,000 ₽", 20, new[] { "Quest A" });

    [Fact]
    public void Parse_keeps_lock_type_and_needs_power()
    {
        Assert.Equal("door", Room.LockType);
        Assert.False(Room.NeedsPower);
        Assert.Equal("item-power-key", Port.Locks[1].KeyId);
        Assert.True(Port.Locks[1].NeedsPower);
    }

    [Fact]
    public void Container_names_come_from_the_feed()
    {
        Assert.Equal("Safe", Feed.ContainerNames["type-safe"]);
        Assert.Equal("Jacket", Feed.ContainerNames["type-jacket"]); // no translation → pretty normalized name
    }

    [Fact]
    public void Near_counts_containers_within_ten_metres_on_the_same_floor_only()
    {
        var n = LockedRooms.Near(Feed, Port, Room.Position);
        Assert.Equal(new[] { ("Jacket", 2), ("Safe", 1) }, n.Containers.Select(c => (c.Name, c.Count)).ToArray());
        // the safe 7 m above and the safe 40 m away are not counted
    }

    [Fact]
    public void Near_counts_loose_spots_and_items_on_the_same_floor_only()
    {
        var n = LockedRooms.Near(Feed, Port, Room.Position);
        Assert.Equal(2, n.LooseSpots);
        Assert.Equal(2, n.Loose.Single(l => l.ItemId == "item-bolts").Spots);
        Assert.Equal(1, n.Loose.Single(l => l.ItemId == "item-ledx").Spots);
        Assert.DoesNotContain(n.Loose, l => l.ItemId == "item-gpu"); // 10 m up, and 30 m away
    }

    [Fact]
    public void Radius_and_floor_tolerance_are_honoured()
    {
        var wide = LockedRooms.Near(Feed, Port, Room.Position, radius: 45);
        Assert.Equal(2, wide.Containers.Single(c => c.Name == "Safe").Count);
        Assert.Contains(wide.Loose, l => l.ItemId == "item-gpu");
        var tall = LockedRooms.Near(Feed, Port, Room.Position, floorTolerance: 12);
        Assert.Contains(tall.Loose, l => l.ItemId == "item-gpu");
    }

    [Fact]
    public void Notable_ranks_loose_items_by_value_then_distance()
    {
        var n = LockedRooms.Near(Feed, Port, Room.Position);
        Assert.Equal(new[] { "item-ledx", "item-bolts" }, LockedRooms.Notable(n, Value).Select(l => l.ItemId).ToArray());
        Assert.Single(LockedRooms.Notable(n, Value, take: 1));
    }

    [Fact]
    public void Describe_shows_key_price_uses_quest_floor_and_labelled_nearby_spawns()
    {
        var n = LockedRooms.Near(Feed, Port, Room.Position);
        var text = LockedRooms.Describe(Room, Key, n, Name, Value, "2nd floor", null);
        Assert.Contains("Key: Room 1 key · flea 50,000 ₽ · 20 uses", text);
        Assert.Contains("Quest key: Quest A", text);
        Assert.Contains("Floor: 2nd floor · height 2 m", text);
        Assert.Contains(LockedRooms.NearbyNote + ", within 10 m:", text);
        Assert.Contains("Containers: Jacket ×2, Safe", text);
        Assert.Contains("Loose (2 spots): LEDX (900,000 ₽), Bolts (20,000 ₽)", text);
        Assert.DoesNotContain("Needs power", text);
    }

    [Fact]
    public void Describe_notes_power_and_empty_surroundings_honestly()
    {
        var lk = Port.Locks[1];
        var n = LockedRooms.Near(Feed, Port, lk.Position);
        var text = LockedRooms.Describe(lk, new LockKeyInfo(null, null, null, Array.Empty<string>()), n, Name, Value, null, null);
        Assert.Contains("Key: unknown key (item-power-key)", text);
        Assert.Contains("Needs power turned on", text);
        Assert.Contains("No tarkov.dev container or loose spawns within 10 m on this floor.", text);
        Assert.DoesNotContain("Quest key", text);
    }

    [Fact]
    public void Describe_caps_long_lists()
    {
        var many = new LockSurroundings(
            Enumerable.Range(0, 7).Select(i => new NearbyContainer("t" + i, "C" + i, 1, i)).ToList(),
            Enumerable.Range(0, 6).Select(i => new NearbyLoose("x" + i, 1, i)).ToList(), 6);
        var text = LockedRooms.Describe(Room, Key, many, id => id.ToUpperInvariant(), _ => null, null, null);
        Assert.Contains("C4, +2 more", text);
        Assert.Contains("Loose (6 spots): X0, X1, X2, X3, +2 more", text);
    }

    [Fact]
    public void Title_uses_the_key_name_and_lock_type()
    {
        Assert.Equal("Locked door · Room 1 key", LockedRooms.Title(Room, Key));
        Assert.Equal("Locked door", LockedRooms.Title(Room, Key with { Name = null }));
        Assert.Equal("Locked lock", LockedRooms.Title(Room with { LockType = null }, Key with { Name = null }));
        Assert.Equal("Room 314", LockedRooms.Title(Room with { Name = "Room 314" }, Key));
    }

    [Fact]
    public void Landmark_is_the_nearest_named_exit_or_switch_in_range()
    {
        var m = Port with
        {
            Extracts = new[] { new ExtractInfo("e1", "Crossroads", "Crossroads", "pmc", new Vec3(320, 2, 300), Array.Empty<Vec3>(), null, null, Array.Empty<string>()) },
            Switches = new[] { new SwitchInfo("s1", "Power switch", new Vec3(305, 2, 300)), new SwitchInfo("s2", "Far", null) },
        };
        Assert.Equal("Power switch", LockedRooms.Landmark(m, Room.Position));
        Assert.Null(LockedRooms.Landmark(m, new Vec3(1000, 0, 1000)));
        Assert.Contains("near Power switch", LockedRooms.Describe(Room, Key, LockedRooms.Near(Feed, m, Room.Position), Name, Value, null, LockedRooms.Landmark(m, Room.Position)));
    }

    [Fact]
    public void Locks_toggle_is_off_by_default_and_saved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tpo-locks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "map-settings.json");
            var store = new TarkovOverlay.Maps.Settings.MapSettingsStore(file);
            Assert.False(store.Settings.ShowLocks);
            store.Settings.ShowLocks = true;
            store.Save();
            Assert.True(new TarkovOverlay.Maps.Settings.MapSettingsStore(file).Settings.ShowLocks);
        }
        finally { Directory.Delete(dir, true); }
    }
}
