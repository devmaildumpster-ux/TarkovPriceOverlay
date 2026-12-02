using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TarkovOverlay.Core.Catalog;

/// <summary>1.6.3: which kind of use stats an item has (from the feed's "properties.propertiesType").</summary>
public enum ItemStatsKind { Key, MedKit, Medical, Painkiller, Surgical, Stim, FoodDrink, Armor, Helmet, Headset }

/// <summary>
/// 1.6.3: use stats for keys, meds, food/drink, armor, helmets and headsets, read from tarkov.dev's item "properties".
/// Every field is optional; null in caches written before 1.6.3 (the card simply leaves the row off).
/// </summary>
public sealed record ItemStats
{
    public ItemStatsKind Kind { get; init; }
    // keys / meds
    public int? Uses { get; init; }
    public double? UseTime { get; init; }
    public IReadOnlyList<string> Cures { get; init; } = Array.Empty<string>();
    // medkits
    public int? Hitpoints { get; init; }
    public int? MaxHealPerUse { get; init; }
    public int? HpCostLightBleed { get; init; }
    public int? HpCostHeavyBleed { get; init; }
    // painkillers / food
    public int? PainkillerDuration { get; init; }
    public int? EnergyImpact { get; init; }
    public int? HydrationImpact { get; init; }
    public int? Energy { get; init; }
    public int? Hydration { get; init; }
    public int? Units { get; init; }
    // armor / helmets
    public int? ArmorClass { get; init; }
    public int? Durability { get; init; }
    public string? ArmorType { get; init; }
    public string? Material { get; init; }
    public IReadOnlyList<string> Zones { get; init; } = Array.Empty<string>();
    public double? SpeedPenalty { get; init; }
    public double? ErgoPenalty { get; init; }
    public double? TurnPenalty { get; init; }
    public double? BluntThroughput { get; init; }
    // headsets
    public int? AmbientVolume { get; init; }
    public int? CompressorGain { get; init; }
    public double? DistanceModifier { get; init; }

    /// <summary>Reads stats from one feed item row; null for item types without use stats.</summary>
    public static ItemStats? Parse(JsonElement row)
    {
        if (FeedParser.Prop(row, "properties") is not { ValueKind: JsonValueKind.Object } p) return null;
        var type = FeedParser.Str(p, "propertiesType");
        var cures = FeedParser.Arr(p, "cures").Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToArray();
        switch (type)
        {
            case "ItemPropertiesKey":
                return new ItemStats { Kind = ItemStatsKind.Key, Uses = FeedParser.Int(p, "uses") };
            case "ItemPropertiesMedKit":
                return new ItemStats
                {
                    Kind = ItemStatsKind.MedKit, Hitpoints = FeedParser.Int(p, "hitpoints"), MaxHealPerUse = FeedParser.Int(p, "maxHealPerUse"),
                    UseTime = FeedParser.Dbl(p, "useTime"), Cures = cures,
                    HpCostLightBleed = FeedParser.Int(p, "hpCostLightBleeding"), HpCostHeavyBleed = FeedParser.Int(p, "hpCostHeavyBleeding"),
                };
            case "ItemPropertiesMedicalItem":
                return new ItemStats { Kind = ItemStatsKind.Medical, Uses = FeedParser.Int(p, "uses"), UseTime = FeedParser.Dbl(p, "useTime"), Cures = cures };
            case "ItemPropertiesPainkiller":
                return new ItemStats
                {
                    Kind = ItemStatsKind.Painkiller, Uses = FeedParser.Int(p, "uses"), UseTime = FeedParser.Dbl(p, "useTime"), Cures = cures,
                    PainkillerDuration = FeedParser.Int(p, "painkillerDuration"), EnergyImpact = FeedParser.Int(p, "energyImpact"), HydrationImpact = FeedParser.Int(p, "hydrationImpact"),
                };
            case "ItemPropertiesSurgicalKit":
                return new ItemStats { Kind = ItemStatsKind.Surgical, Uses = FeedParser.Int(p, "uses"), UseTime = FeedParser.Dbl(p, "useTime"), Cures = cures };
            case "ItemPropertiesStim":
                return new ItemStats { Kind = ItemStatsKind.Stim, UseTime = FeedParser.Dbl(p, "useTime"), Cures = cures };
            case "ItemPropertiesFoodDrink":
                return new ItemStats { Kind = ItemStatsKind.FoodDrink, Energy = FeedParser.Int(p, "energy"), Hydration = FeedParser.Int(p, "hydration"), Units = FeedParser.Int(p, "units") };
            case "ItemPropertiesArmor" or "ItemPropertiesHelmet" or "ItemPropertiesChestRig":
            {
                var cls = FeedParser.Int(p, "class");
                if (cls is not > 0) return null; // unarmored rigs
                var slots = FeedParser.Arr(p, "armorSlots").ToList();
                var zones = FeedParser.Arr(p, "zones").Concat(slots.SelectMany(s => FeedParser.Arr(s, "zones")))
                    .Where(z => z.ValueKind == JsonValueKind.String).Select(z => z.GetString()!).ToList();
                var material = slots.Select(s => FeedParser.Str(s, "armorMaterial")).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m))
                    ?? FeedParser.Str(p, "armorMaterial") ?? (FeedParser.Prop(p, "material") is { ValueKind: JsonValueKind.Object } mo ? FeedParser.Str(mo, "name") : null);
                return new ItemStats
                {
                    Kind = type == "ItemPropertiesHelmet" ? ItemStatsKind.Helmet : ItemStatsKind.Armor,
                    ArmorClass = cls, Durability = FeedParser.Int(p, "durability"), ArmorType = FeedParser.Str(p, "armorType"), Material = material,
                    Zones = ArmorZones.Readable(zones), SpeedPenalty = FeedParser.Dbl(p, "speedPenalty"), ErgoPenalty = FeedParser.Dbl(p, "ergoPenalty"),
                    TurnPenalty = FeedParser.Dbl(p, "turnPenalty"), BluntThroughput = FeedParser.Dbl(p, "bluntThroughput"),
                };
            }
            case "ItemPropertiesHeadphone":
                return new ItemStats
                {
                    Kind = ItemStatsKind.Headset, AmbientVolume = FeedParser.Int(p, "ambientVolume"), CompressorGain = FeedParser.Int(p, "compressorGain"),
                    DistanceModifier = FeedParser.Dbl(p, "distanceModifier"),
                };
            default:
                return null;
        }
    }
}

/// <summary>Collider names ("Collider Type RibcageUp", "Armor Zone Plate_…_chest") → short body-area words in a stable order.</summary>
public static class ArmorZones
{
    private static readonly (string Needle, string Word)[] Map =
    {
        ("ParietalHead", "top"), ("BackHead", "nape"), ("Ears", "ears"), ("Eyes", "eyes"), ("Jaw", "jaw"), ("HeadCommon", "head"),
        ("NeckFront", "neck"), ("NeckBack", "neck"),
        ("_chest", "front plate"), ("_back", "back plate"), ("_side", "side plates"),
        ("Ribcage", "thorax"), ("SpineTop", "thorax"), ("SideChest", "thorax"),
        ("SpineDown", "stomach"), ("Pelvis", "stomach"),
        ("UpperArm", "arms"), ("Groin", "groin"), ("Buttocks", "groin"),
    };

    private static readonly string[] Order = { "top", "nape", "ears", "eyes", "jaw", "head", "neck", "thorax", "stomach", "arms", "groin", "front plate", "back plate", "side plates" };

    public static IReadOnlyList<string> Readable(IEnumerable<string> zones)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var z in zones)
            foreach (var (needle, word) in Map)
                if (z.Contains(needle, StringComparison.OrdinalIgnoreCase)) { set.Add(word); break; }
        return Order.Where(set.Contains).ToArray();
    }
}
