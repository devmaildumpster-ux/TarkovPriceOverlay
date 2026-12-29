using System.Text.Json;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Labyrinth;

namespace TarkovOverlay.Maps.Loot;

/// <summary>1.9.1: a permanent static key or keycard spawn on a map (guaranteed single-item loose spawn or authored override).</summary>
public sealed record StaticKeySpot(
    string ItemId,
    string ShortName,
    string Name,
    Vec3 Position,
    string? Note = null,
    bool FromOverride = false);

public sealed record StaticKeyOverride(
    string Map,
    string ItemId,
    string ShortName,
    string Name,
    Vec3 Position,
    string? Note);

/// <summary>
/// 1.9.1: Identifies guaranteed static key and keycard spawns across all maps from tarkov.dev's loose loot feed
/// (spots whose possible item pool is exactly one key/keycard item) merged with a small authored overrides table
/// for fixed spawns that the feed clusters with nearby loose items (such as Icebreaker's engine room keycard).
/// </summary>
public static class StaticKeySpawns
{
    /// <summary>
    /// Items tarkov.dev tags with types:["keys"] because EFT puts them in the key/special category,
    /// but which are puzzle tools rather than keys or keycards.
    /// </summary>
    private static readonly HashSet<string> NonKeyToolIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "678fa929819ddc4c350c0317", // Valve handwheel (Labyrinth Ch2 puzzle tool)
        "67ab3d4b83869afd170fdd3f", // BBQ-S43 gas torch (Labyrinth Ch3/Ch5 & Icebreaker tool)
    };

    private static readonly Lazy<IReadOnlyList<StaticKeyOverride>> EmbeddedOverrides = new(LoadEmbeddedOverrides);

    public static IReadOnlyList<StaticKeyOverride> DefaultOverrides => EmbeddedOverrides.Value;

    /// <summary>True when <paramref name="item"/> is a key, keycard, quest key, or access pass (and not a puzzle tool).</summary>
    public static bool IsKeyItem(CatalogItem? item)
    {
        if (item == null) return false;
        if (NonKeyToolIds.Contains(item.Id)) return false;
        foreach (var t in item.Types)
            if (string.Equals(t, "keys", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// Finds all static key spawns on <paramref name="map"/> from its loose loot feed + authored overrides.
    /// When <paramref name="suppressActiveLabyrinthMarkers"/> is supplied (e.g. active Labyrinth start room),
    /// matching key spawns are omitted so the Labyrinth helper's styled markers win without double-rendering.
    /// </summary>
    public static IReadOnlyList<StaticKeySpot> Find(
        MapInfo? map,
        IReadOnlyDictionary<string, CatalogItem> catalog,
        IReadOnlyList<StaticKeyOverride>? overrides = null,
        IReadOnlyList<LabyrinthMarker>? suppressActiveLabyrinthMarkers = null)
    {
        if (map == null) return Array.Empty<StaticKeySpot>();

        var result = new List<StaticKeySpot>();

        // 1. Single-item key spots from tarkov.dev loose loot
        foreach (var spot in map.LootLoose)
        {
            if (spot.ItemIds.Count != 1) continue;
            var itemId = spot.ItemIds[0];
            if (!catalog.TryGetValue(itemId, out var item) || !IsKeyItem(item)) continue;
            var shortName = string.IsNullOrWhiteSpace(item.ShortName) ? item.Name : item.ShortName!;
            result.Add(new StaticKeySpot(itemId, shortName, item.Name, spot.Position));
        }

        // 2. Merge authored overrides for this map (deduplicating against feed spots within 2 m)
        var ovs = overrides ?? DefaultOverrides;
        foreach (var ov in ovs)
        {
            if (!string.Equals(ov.Map, map.NormalizedName, StringComparison.OrdinalIgnoreCase))
                continue;
            bool duplicate = result.Any(existing =>
                string.Equals(existing.ItemId, ov.ItemId, StringComparison.OrdinalIgnoreCase)
                && Dist2DSq(existing.Position, ov.Position) <= 4.0);
            if (duplicate) continue;

            string shortName = ov.ShortName;
            string name = ov.Name;
            if (catalog.TryGetValue(ov.ItemId, out var item))
            {
                if (!string.IsNullOrWhiteSpace(item.ShortName)) shortName = item.ShortName!;
                if (!string.IsNullOrWhiteSpace(item.Name)) name = item.Name;
            }
            result.Add(new StaticKeySpot(ov.ItemId, shortName, name, ov.Position, ov.Note, FromOverride: true));
        }

        // 3. Suppress spots already represented by active Labyrinth helper markers (no double-render)
        if (suppressActiveLabyrinthMarkers is { Count: > 0 })
        {
            result.RemoveAll(sk => suppressActiveLabyrinthMarkers.Any(lm =>
                !string.IsNullOrEmpty(lm.ItemId)
                && string.Equals(lm.ItemId, sk.ItemId, StringComparison.OrdinalIgnoreCase)
                && Dist2DSq(lm.Position, sk.Position) <= 2.25));
        }

        return result;
    }

    public static IReadOnlyList<StaticKeyOverride> LoadEmbeddedOverrides()
    {
        using var s = typeof(StaticKeySpawns).Assembly.GetManifestResourceStream("TarkovOverlay.Maps.static-key-overrides.json");
        if (s == null) return Array.Empty<StaticKeyOverride>();
        using var r = new StreamReader(s);
        return ParseOverrides(r.ReadToEnd());
    }

    public static IReadOnlyList<StaticKeyOverride> ParseOverrides(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<StaticKeyOverride>();
        if (!doc.RootElement.TryGetProperty("overrides", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var el in arr.EnumerateArray())
        {
            if (!el.TryGetProperty("position", out var posEl) || posEl.ValueKind != JsonValueKind.Object)
                continue; // skip placeholder overrides without coordinates
            var map = el.GetProperty("map").GetString();
            var itemId = el.GetProperty("itemId").GetString();
            if (string.IsNullOrWhiteSpace(map) || string.IsNullOrWhiteSpace(itemId)) continue;
            var pos = new Vec3(
                posEl.GetProperty("x").GetDouble(),
                posEl.GetProperty("y").GetDouble(),
                posEl.GetProperty("z").GetDouble());
            var shortName = el.TryGetProperty("shortName", out var sn) && sn.ValueKind == JsonValueKind.String ? sn.GetString()! : itemId;
            var name = el.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : shortName;
            var note = el.TryGetProperty("note", out var nt) && nt.ValueKind == JsonValueKind.String ? nt.GetString() : null;
            list.Add(new StaticKeyOverride(map, itemId, shortName, name, pos, note));
        }
        return list;
    }

    private static double Dist2DSq(Vec3 a, Vec3 b)
    {
        double dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }
}
