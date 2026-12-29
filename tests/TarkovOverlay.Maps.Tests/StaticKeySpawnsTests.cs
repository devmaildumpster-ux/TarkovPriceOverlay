using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Labyrinth;
using TarkovOverlay.Maps.Loot;
using TarkovOverlay.Maps.Settings;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class StaticKeySpawnsTests
{
    private static CatalogItem Item(string id, string shortName, string name, params string[] types) =>
        new() { Id = id, ShortName = shortName, Name = name, Types = types };

    [Fact]
    public void Classifies_single_item_keys_only_and_excludes_multi_item_non_keys_and_puzzle_tools()
    {
        var catalog = new Dictionary<string, CatalogItem>
        {
            ["k1"] = Item("k1", "Dorm 206", "Dorm room 206 key", "keys"),
            ["k2"] = Item("k2", "Unknown", "Unknown key", "keys", "noFlea"), // quest-only key
            ["kc"] = Item("kc", "Blue", "TerraGroup Labs keycard (Blue)", "keys"),
            ["stim"] = Item("stim", "Propital", "Propital regenerative stimulant injector", "injectors", "meds"),
            ["holder"] = Item("holder", "Keycard", "Keycard holder case", "container", "markedOnly"),
            ["678fa929819ddc4c350c0317"] = Item("678fa929819ddc4c350c0317", "Wheel", "Valve handwheel", "keys", "noFlea", "specialSlot"),
            ["67ab3d4b83869afd170fdd3f"] = Item("67ab3d4b83869afd170fdd3f", "BBQ-S43", "BBQ-S43 gas torch", "keys", "noFlea", "specialSlot"),
        };

        var map = new MapInfo("m1", "Customs", "customs", null, null, Array.Empty<ExtractInfo>(), Array.Empty<TransitInfo>(), Array.Empty<SwitchInfo>())
        {
            LootLoose = new[]
            {
                new LootLooseSpot(new[] { "k1" }, new Vec3(1, 0, 1)),                    // YES: single-item key
                new LootLooseSpot(new[] { "k2" }, new Vec3(2, 0, 2)),                    // YES: single-item quest key
                new LootLooseSpot(new[] { "kc" }, new Vec3(3, 0, 3)),                    // YES: single-item keycard
                new LootLooseSpot(new[] { "k1", "stim" }, new Vec3(4, 0, 4)),            // NO: multi-item spot
                new LootLooseSpot(new[] { "stim" }, new Vec3(5, 0, 5)),                  // NO: non-key
                new LootLooseSpot(new[] { "holder" }, new Vec3(6, 0, 6)),                // NO: keycard holder container
                new LootLooseSpot(new[] { "678fa929819ddc4c350c0317" }, new Vec3(7, 0, 7)), // NO: Valve handwheel tool
                new LootLooseSpot(new[] { "67ab3d4b83869afd170fdd3f" }, new Vec3(8, 0, 8)), // NO: BBQ-S43 gas torch tool
            }
        };

        var found = StaticKeySpawns.Find(map, catalog, overrides: Array.Empty<StaticKeyOverride>());
        Assert.Equal(3, found.Count);
        Assert.Contains(found, s => s.ItemId == "k1" && s.ShortName == "Dorm 206");
        Assert.Contains(found, s => s.ItemId == "k2" && s.ShortName == "Unknown");
        Assert.Contains(found, s => s.ItemId == "kc" && s.ShortName == "Blue");
    }

    [Fact]
    public void Merges_icebreaker_overrides_and_deduplicates_against_feed_spots()
    {
        var catalog = new Dictionary<string, CatalogItem>
        {
            ["69bb3ec9f609db77390b0e1a"] = Item("69bb3ec9f609db77390b0e1a", "CQ", "Boreas crew quarters keycard", "keys"),
            ["69bb3e54d6c67f6265004ab9"] = Item("69bb3e54d6c67f6265004ab9", "ER", "Boreas engine room keycard", "keys"),
            ["69bb3f278af9f360ee010a7a"] = Item("69bb3f278af9f360ee010a7a", "C-1", "Compartment C-1 keycard", "keys"),
            ["stim"] = Item("stim", "Propital", "Propital", "meds"),
        };

        var icebreaker = new MapInfo("ice", "Icebreaker", "icebreaker", null, null, Array.Empty<ExtractInfo>(), Array.Empty<TransitInfo>(), Array.Empty<SwitchInfo>())
        {
            LootLoose = new[]
            {
                new LootLooseSpot(new[] { "69bb3ec9f609db77390b0e1a" }, new Vec3(3.61, 24.74, 28.35)),
                // Clustered ER keycard spot in the feed (3 items -> skipped by single-item filter, covered by override)
                new LootLooseSpot(new[] { "69bb3e54d6c67f6265004ab9", "stim", "stim" }, new Vec3(-0.86, 18.72, 24.88)),
            }
        };

        var found = StaticKeySpawns.Find(icebreaker, catalog);
        Assert.Equal(3, found.Count);
        Assert.Contains(found, s => s.ItemId == "69bb3ec9f609db77390b0e1a" && !s.FromOverride);
        Assert.Contains(found, s => s.ItemId == "69bb3e54d6c67f6265004ab9" && s.ShortName == "ER" && s.FromOverride);
        Assert.Contains(found, s => s.ItemId == "69bb3f278af9f360ee010a7a" && s.ShortName == "C-1" && s.FromOverride);

        // If the feed later turns ER into a single-item spot at the same position, override deduplicates
        var iceWithSingleEr = icebreaker with
        {
            LootLoose = icebreaker.LootLoose.Concat(new[]
            {
                new LootLooseSpot(new[] { "69bb3e54d6c67f6265004ab9" }, new Vec3(-0.80, 18.72, 24.90))
            }).ToList()
        };
        var deduped = StaticKeySpawns.Find(iceWithSingleEr, catalog);
        Assert.Single(deduped, s => s.ItemId == "69bb3e54d6c67f6265004ab9");
    }

    [Fact]
    public void Suppresses_active_labyrinth_room_keys_to_avoid_double_rendering()
    {
        var catalog = new Dictionary<string, CatalogItem>
        {
            ["679baa2c61f588ae2b062a24"] = Item("679baa2c61f588ae2b062a24", "Key 01", "Key 01", "keys"),
            ["679baa4f59b8961f370dd683"] = Item("679baa4f59b8961f370dd683", "Key 02", "Key 02", "keys"),
            ["679bab714e9ca6b3d80586b4"] = Item("679bab714e9ca6b3d80586b4", "Corpses", "Corpse room key", "keys"),
        };

        var lab = new MapInfo("lab", "The Labyrinth", "the-labyrinth", null, null, Array.Empty<ExtractInfo>(), Array.Empty<TransitInfo>(), Array.Empty<SwitchInfo>())
        {
            LootLoose = new[]
            {
                new LootLooseSpot(new[] { "679baa2c61f588ae2b062a24" }, new Vec3(-42.56, 0.50, 64.85)),
                new LootLooseSpot(new[] { "679baa4f59b8961f370dd683" }, new Vec3(7.25, 0.73, -31.91)),
                new LootLooseSpot(new[] { "679bab714e9ca6b3d80586b4" }, new Vec3(5.35, 0.59, 40.97)),
            }
        };

        var ch1Markers = LabyrinthPuzzleCatalog.Default.MarkersForRoom(LabyrinthPuzzleCatalog.Default.ResolveMarkers(lab), 1);
        var found = StaticKeySpawns.Find(lab, catalog, suppressActiveLabyrinthMarkers: ch1Markers);

        // Key 01 in active Chamber 1 is suppressed; Key 02 and Corpse room key stay
        Assert.DoesNotContain(found, s => s.ItemId == "679baa2c61f588ae2b062a24");
        Assert.Contains(found, s => s.ItemId == "679baa4f59b8961f370dd683");
        Assert.Contains(found, s => s.ItemId == "679bab714e9ca6b3d80586b4");
    }

    [Fact]
    public void MapSettings_defaults_enable_static_keys_and_labyrinth_helper()
    {
        var s = new MapSettings();
        Assert.True(s.ShowStaticKeys);
        Assert.True(s.ShowLabyrinthHelper);
    }
}
