using System.Text.Json;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Presentation;
using TarkovOverlay.Tests.Fixtures;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>1.6.3: key uses / doors / quest keys, meds, food, armor and headset rows on the item card.</summary>
public class ItemStatsTests
{
    private static ItemStats? Parse(string propertiesJson)
    {
        using var d = JsonDocument.Parse("{\"id\":\"x\",\"properties\":" + propertiesJson + "}");
        return ItemStats.Parse(d.RootElement);
    }

    private static CatalogItem Item(string id, string name, ItemStats? stats) => new() { Id = id, Name = name, Stats = stats, Width = 1, Height = 1 };

    private static CardBuilder Builder(IEnumerable<CatalogItem> items, CardOptions? o = null, List<QuestInfo>? quests = null)
    {
        var snap = new CatalogSnapshot { ModeId = "regular", FetchedAt = DateTimeOffset.UtcNow, Items = items.ToDictionary(i => i.Id), Quests = quests };
        return new CardBuilder(new CatalogContext(snap, () => snap.FetchedAt), null, () => snap.FetchedAt, o);
    }

    [Fact]
    public void Key_uses_parse()
    {
        var s = Parse("""{"propertiesType":"ItemPropertiesKey","uses":40}""")!;
        Assert.Equal(ItemStatsKind.Key, s.Kind);
        Assert.Equal(40, s.Uses);
    }

    [Fact]
    public void Medkit_parses_hp_heal_cures_and_bleed_costs()
    {
        var s = Parse("""{"propertiesType":"ItemPropertiesMedKit","hitpoints":400,"useTime":3,"maxHealPerUse":85,"cures":["LightBleeding","HeavyBleeding"],"hpCostLightBleeding":45,"hpCostHeavyBleeding":175}""")!;
        Assert.Equal((ItemStatsKind.MedKit, 400, 85, 45, 175), (s.Kind, s.Hitpoints, s.MaxHealPerUse, s.HpCostLightBleed, s.HpCostHeavyBleed));
        Assert.Equal(new[] { "LightBleeding", "HeavyBleeding" }, s.Cures);
    }

    [Fact]
    public void Painkiller_food_and_headset_parse()
    {
        var p = Parse("""{"propertiesType":"ItemPropertiesPainkiller","uses":4,"useTime":3,"cures":["Pain"],"painkillerDuration":80,"energyImpact":-1,"hydrationImpact":-2}""")!;
        Assert.Equal((4, 80, -1, -2), (p.Uses, p.PainkillerDuration, p.EnergyImpact, p.HydrationImpact));
        var f = Parse("""{"propertiesType":"ItemPropertiesFoodDrink","energy":0,"hydration":60,"units":60}""")!;
        Assert.Equal((ItemStatsKind.FoodDrink, 0, 60, 60), (f.Kind, f.Energy, f.Hydration, f.Units));
        var h = Parse("""{"propertiesType":"ItemPropertiesHeadphone","ambientVolume":-50,"compressorGain":3,"distanceModifier":1.03}""")!;
        Assert.Equal((ItemStatsKind.Headset, -50, 3), (h.Kind, h.AmbientVolume, h.CompressorGain));
    }

    [Fact]
    public void Helmet_reads_class_durability_material_and_readable_zones()
    {
        var s = Parse("""{"propertiesType":"ItemPropertiesHelmet","class":3,"durability":63,"armorType":"Light","ergoPenalty":-0.01,"armorSlots":[{"zones":["Collider Type ParietalHead"],"armorMaterial":"Aramid"},{"zones":["Collider Type BackHead"]},{"zones":["Collider Type Ears"]}]}""")!;
        Assert.Equal(ItemStatsKind.Helmet, s.Kind);
        Assert.Equal((3, 63, "Aramid"), (s.ArmorClass, s.Durability, s.Material));
        Assert.Equal(new[] { "top", "nape", "ears" }, s.Zones);
    }

    [Fact]
    public void Unarmored_rig_and_other_types_have_no_stats()
    {
        Assert.Null(Parse("""{"propertiesType":"ItemPropertiesChestRig","class":0,"capacity":12}"""));
        Assert.Null(Parse("""{"propertiesType":"ItemPropertiesWeaponMod","ergonomics":5}"""));
        using var d = JsonDocument.Parse("""{"id":"x"}""");
        Assert.Null(ItemStats.Parse(d.RootElement));
    }

    [Fact]
    public void Armor_zones_map_colliders_and_plates_in_body_order()
    {
        var z = ArmorZones.Readable(new[] { "Collider Type Pelvis", "Armor Zone Plate_Granit_SAPI_chest", "Collider Type RibcageUp", "Collider Type SpineTop", "Collider Type NeckFront", "Collider Type LeftUpperArm", "Armor Zone Plate_Granit_SSAPI_side_left_low" });
        Assert.Equal(new[] { "neck", "thorax", "stomach", "arms", "front plate", "side plates" }, z);
    }

    [Fact]
    public void Key_row_shows_uses_doors_and_quest()
    {
        var key = Item("key-a", "Dorm room 314 key", new ItemStats { Kind = ItemStatsKind.Key, Uses = 20 });
        var quest = new QuestInfo("q1", "Chemical - Part 1", null, null, Array.Empty<string>(), Array.Empty<QuestHandIn>(), false) { KeyIds = new[] { "key-a" } };
        var b = Builder(new[] { key }, new CardOptions { KeyDoors = id => id == "key-a" ? new[] { "Customs (door)" } : Array.Empty<string>() }, new() { quest });
        var row = Assert.Single(b.StatsRows(key));
        Assert.Equal("Key", row.Label);
        Assert.Equal("20 uses", row.Value);
        Assert.Equal("Opens Customs (door) · Quest key: Chemical - Part 1", row.Detail);
        Assert.Contains(b.Full(key, compact: true).Rows, r => r.Label == "Key");
    }

    [Fact]
    public void Key_without_map_data_does_not_claim_no_lock()
    {
        var key = Item("key-b", "Some key", new ItemStats { Kind = ItemStatsKind.Key, Uses = 1 });
        var row = Assert.Single(Builder(new[] { key }).StatsRows(key));
        Assert.Equal("1 use", row.Value);
        Assert.Null(row.Detail);
        var loaded = Assert.Single(Builder(new[] { key }, new CardOptions { KeyDoors = _ => Array.Empty<string>() }).StatsRows(key));
        Assert.Equal("no lock on the map data", loaded.Detail);
    }

    [Fact]
    public void Key_doors_list_is_capped_for_a_compact_card()
    {
        var key = Item("key-c", "Master key", new ItemStats { Kind = ItemStatsKind.Key, Uses = 10 });
        var row = Builder(new[] { key }, new CardOptions { KeyDoors = _ => new[] { "A (door)", "B (door)", "C (door)", "D (door)", "E (door)" } }).StatsRows(key)[0];
        Assert.Equal("Opens A (door); B (door); C (door); +2 more", row.Detail);
    }

    [Fact]
    public void Medkit_painkiller_food_armor_and_headset_rows_are_compact()
    {
        var med = Item("m", "AI-2", new ItemStats { Kind = ItemStatsKind.MedKit, Hitpoints = 400, MaxHealPerUse = 85, UseTime = 3, Cures = new[] { "LightBleeding", "HeavyBleeding" }, HpCostLightBleed = 45, HpCostHeavyBleed = 175 });
        var pk = Item("p", "Analgin", new ItemStats { Kind = ItemStatsKind.Painkiller, Uses = 4, PainkillerDuration = 80, EnergyImpact = 0, HydrationImpact = -5, Cures = new[] { "Pain" } });
        var water = Item("w", "Water", new ItemStats { Kind = ItemStatsKind.FoodDrink, Energy = 0, Hydration = 60, Units = 60 });
        var helm = Item("h", "Helmet", new ItemStats { Kind = ItemStatsKind.Helmet, ArmorClass = 4, Durability = 45, Material = "Aramid", Zones = new[] { "top", "nape" }, ArmorType = "Light", ErgoPenalty = -0.02 });
        var head = Item("hs", "Headset", new ItemStats { Kind = ItemStatsKind.Headset, AmbientVolume = -50, CompressorGain = 3, DistanceModifier = 1.03 });
        var surg = Item("s", "Surv12", new ItemStats { Kind = ItemStatsKind.Surgical, Uses = 15, Cures = new[] { "LostLimb" } });
        var b = Builder(new[] { med, pk, water, helm, head, surg });
        var r = b.StatsRows(med)[0];
        Assert.Equal(("Medkit", "400 HP · 85/use"), (r.Label, r.Value));
        Assert.Equal("treats light bleed, heavy bleed · light bleed −45, heavy bleed −175 HP · 3 s", r.Detail);
        r = b.StatsRows(pk)[0];
        Assert.Equal(("Painkiller", "4 uses · 80 s"), (r.Label, r.Value));
        Assert.Equal("treats pain · hydration -5 per use", r.Detail);
        r = b.StatsRows(water)[0];
        Assert.Equal(("Drink", "hydration +60", "60 units"), (r.Label, r.Value, r.Detail));
        r = b.StatsRows(helm)[0];
        Assert.Equal(("Helmet", "Class 4 · 45 dur"), (r.Label, r.Value));
        Assert.Equal("top, nape · Aramid · light · ergo -2%", r.Detail);
        r = b.StatsRows(head)[0];
        Assert.Equal(("Headset", "ambient -50 dB", "gain +3 dB · distance ×1.03"), (r.Label, r.Value, r.Detail));
        Assert.Equal(("Surgery", "15 uses", "treats destroyed limb"), (b.StatsRows(surg)[0].Label, b.StatsRows(surg)[0].Value, b.StatsRows(surg)[0].Detail));
    }

    [Fact]
    public void Items_without_stats_or_with_stats_turned_off_get_no_row()
    {
        var plain = Item("x", "Bolts", null);
        Assert.Empty(Builder(new[] { plain }).StatsRows(plain));
        var key = Item("k", "Key", new ItemStats { Kind = ItemStatsKind.Key, Uses = 5 });
        Assert.DoesNotContain(Builder(new[] { key }, new CardOptions { ShowItemStats = false }).Full(key, compact: true).Rows, r => r.Label == "Key");
    }

    [Fact]
    public void Live_feed_items_get_stats_and_old_caches_still_load()
    {
        var items = LiveCatalog.Pve.Items;
        Assert.Equal(40, items["5913915886f774123603c392"].Stats!.Uses); // a key
        Assert.Equal(400, items["544fb45d4bdc2dee738b4568"].Stats!.Hitpoints); // AI-2
        Assert.True(items.Values.Count(i => i.Stats?.Kind == ItemStatsKind.Key) > 100);
        var old = JsonSerializer.Deserialize<CatalogItem>("""{"Id":"a","Name":"A"}""")!;
        Assert.Null(old.Stats);
        var back = JsonSerializer.Deserialize<CatalogItem>(JsonSerializer.Serialize(items["544fb45d4bdc2dee738b4568"]))!;
        Assert.Equal(85, back.Stats!.MaxHealPerUse);
    }

    [Fact]
    public void Quest_keys_come_from_needed_keys_and_objective_required_keys()
    {
        using var d = JsonDocument.Parse("""{"neededKeys":[{"map":"m","keys":["k1",{"id":"k2"}]}],"objectives":[{"requiredKeys":[["k3","k1"]]},{"requiredKeys":["k4"]}]}""");
        Assert.Equal(new[] { "k1", "k2", "k3", "k4" }, FeedParser.QuestKeys(d.RootElement));
        var q = JsonSerializer.Deserialize<QuestInfo>("""{"Id":"q","Name":"Q","TraderId":null,"MinPlayerLevel":null,"PrerequisiteTaskIds":[],"HandIns":[],"KappaRequired":false}""")!;
        Assert.Empty(q.KeyIds);
    }
}
