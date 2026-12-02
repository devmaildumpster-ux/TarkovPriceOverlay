using System.Globalization;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Loot;

public sealed record NearbyContainer(string TypeId, string Name, int Count, double Nearest);
public sealed record NearbyLoose(string ItemId, int Spots, double Nearest);

/// <summary>What tarkov.dev places around a lock: container spots and loose spawn spots (and the items each can roll).</summary>
public sealed record LockSurroundings(IReadOnlyList<NearbyContainer> Containers, IReadOnlyList<NearbyLoose> Loose, int LooseSpots);

/// <summary>Key facts for a lock's hover, prepared by the app from the price catalog (all optional).</summary>
public sealed record LockKeyInfo(string? Name, string? Price, int? Uses, IReadOnlyList<string> Quests);

/// <summary>
/// 1.6.3: the always-on locked doors layer. tarkov.dev has no per-room loot table (and no permissively licensed one exists),
/// so "what can spawn here" is the containers and loose spawns tarkov.dev places within ~10 m of the lock on the same floor,
/// always labelled as nearby spawns, never as a guaranteed loot list.
/// </summary>
public static class LockedRooms
{
    public const double DefaultRadius = 10;
    /// <summary>Height difference (m) still counted as the same floor.</summary>
    public const double FloorTolerance = 3;
    public const string NearbyNote = "Nearby tarkov.dev spawns (possible, not a loot table for this room)";

    private static double Dist2D(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
    private static bool Close(Vec3 a, Vec3 b, double r, double floor) => Math.Abs(a.Y - b.Y) <= floor && Dist2D(a, b) <= r;

    public static LockSurroundings Near(MapFeed feed, MapInfo map, Vec3 p, double radius = DefaultRadius, double floorTolerance = FloorTolerance)
    {
        var containers = map.LootContainers.Where(c => Close(c.Position, p, radius, floorTolerance))
            .GroupBy(c => c.TypeId)
            .Select(g => new NearbyContainer(g.Key, feed.ContainerNames.TryGetValue(g.Key, out var n) ? n : "Container", g.Count(), g.Min(c => Dist2D(c.Position, p))))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Nearest).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        var spots = map.LootLoose.Where(l => Close(l.Position, p, radius, floorTolerance)).ToList();
        var loose = spots.SelectMany(s => s.ItemIds.Distinct().Select(id => (id, d: Dist2D(s.Position, p))))
            .GroupBy(x => x.id).Select(g => new NearbyLoose(g.Key, g.Count(), g.Min(x => x.d)))
            .OrderBy(l => l.Nearest).ThenBy(l => l.ItemId, StringComparer.Ordinal).ToList();
        return new LockSurroundings(containers, loose, spots.Count);
    }

    /// <summary>Loose items worth naming: highest value first (unknown value last), then nearest.</summary>
    public static IReadOnlyList<NearbyLoose> Notable(LockSurroundings s, Func<string, long?> value, int take = 4) =>
        s.Loose.OrderByDescending(l => value(l.ItemId) ?? -1).ThenBy(l => l.Nearest).Take(take).ToList();

    /// <summary>Nearest named exit / switch / transit within <paramref name="max"/> m, as a landmark for an unnamed lock.</summary>
    public static string? Landmark(MapInfo map, Vec3 p, double max = 40)
    {
        var cands = map.Extracts.Select(e => (e.Name, e.Position))
            .Concat(map.Switches.Where(s => s.Position != null).Select(s => (s.Name, s.Position!.Value)))
            .Concat(map.Transits.Select(t => (t.Description, t.Position)))
            .Where(c => !string.IsNullOrWhiteSpace(c.Item1))
            .Select(c => (c.Item1, d: Dist2D(c.Item2, p))).Where(c => c.d <= max).OrderBy(c => c.d).ToList();
        return cands.Count == 0 ? null : cands[0].Item1;
    }

    public static string Title(LockSpot lk, LockKeyInfo key)
    {
        var what = string.IsNullOrWhiteSpace(lk.LockType) ? "Lock" : char.ToUpperInvariant(lk.LockType![0]) + lk.LockType[1..].ToLowerInvariant();
        return lk.Name is { Length: > 0 } n ? n : key.Name is { Length: > 0 } k ? $"Locked {what.ToLowerInvariant()} · {k}" : $"Locked {what.ToLowerInvariant()}";
    }

    public static string Describe(LockSpot lk, LockKeyInfo key, LockSurroundings near, Func<string, string?> itemName, Func<string, long?> value,
        string? floor, string? landmark, Func<long, string>? money = null)
    {
        money ??= v => v.ToString("N0", CultureInfo.InvariantCulture) + " ₽";
        var lines = new List<string>();
        var keyParts = new List<string> { "Key: " + (key.Name ?? "unknown key (" + lk.KeyId + ")") };
        if (key.Price != null) keyParts.Add(key.Price);
        if (key.Uses is > 0) keyParts.Add($"{key.Uses} use{(key.Uses == 1 ? "" : "s")}");
        lines.Add(string.Join(" · ", keyParts));
        if (key.Quests.Count > 0) lines.Add("Quest key: " + string.Join(", ", key.Quests.Take(2)) + (key.Quests.Count > 2 ? $" +{key.Quests.Count - 2}" : ""));
        if (lk.NeedsPower) lines.Add("Needs power turned on");
        var where = new List<string>();
        if (floor != null) where.Add("Floor: " + floor);
        if (landmark != null) where.Add("near " + landmark);
        where.Add(string.Create(CultureInfo.InvariantCulture, $"height {lk.Position.Y:0.#} m"));
        lines.Add(string.Join(" · ", where));
        if (near.Containers.Count == 0 && near.LooseSpots == 0)
        {
            lines.Add($"No tarkov.dev container or loose spawns within {DefaultRadius:0} m on this floor.");
            return string.Join("\n", lines);
        }
        lines.Add($"{NearbyNote}, within {DefaultRadius:0} m:");
        if (near.Containers.Count > 0)
            lines.Add("  Containers: " + string.Join(", ", near.Containers.Take(5).Select(c => c.Count > 1 ? $"{c.Name} ×{c.Count}" : c.Name))
                + (near.Containers.Count > 5 ? $", +{near.Containers.Count - 5} more" : ""));
        if (near.LooseSpots > 0)
        {
            var top = Notable(near, value);
            var names = top.Select(l => (itemName(l.ItemId) ?? "item") + (value(l.ItemId) is > 0 and var v ? $" ({money(v)})" : "")).ToList();
            int more = near.Loose.Count - top.Count;
            lines.Add($"  Loose ({near.LooseSpots} spot{(near.LooseSpots == 1 ? "" : "s")}): " + string.Join(", ", names) + (more > 0 ? $", +{more} more" : ""));
        }
        return string.Join("\n", lines);
    }
}
