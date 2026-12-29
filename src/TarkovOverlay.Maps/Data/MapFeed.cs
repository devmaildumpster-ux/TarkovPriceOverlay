using System.Text.Json;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Data;

public sealed record ExtractInfo(
    string Id, string Name, string RawName, string? Faction, Vec3 Position, IReadOnlyList<Vec3> Outline,
    string? TransferItemId, double? TransferCount, IReadOnlyList<string> SwitchIds);

public sealed record TransitInfo(string Id, string Description, string? TargetMapId, Vec3 Position, IReadOnlyList<Vec3> Outline);

public sealed record SwitchInfo(string Id, string Name, Vec3? Position);

/// <summary>A container of a known type (Jacket, Safe, Dead Scav, …). The API gives the type and position, not what can spawn inside.</summary>
public sealed record LootContainerSpot(string TypeId, Vec3 Position);

/// <summary>A loose world spawn that can roll one of the listed item ids (possible, not guaranteed).</summary>
public sealed record LootLooseSpot(IReadOnlyList<string> ItemIds, Vec3 Position);

/// <summary>A locked door or room and the key item id that opens it. 1.6.3: lock type ("door", "container", …) and whether it needs power.</summary>
public sealed record LockSpot(string KeyId, Vec3 Position, string? Name, string? LockType = null, bool NeedsPower = false);

/// <summary>1.6.3: one boss spawn zone ("Stronghold") with its chance when the boss spawns, and the spawn points inside it.</summary>
public sealed record BossSpawnArea(string Key, string Name, double Chance, IReadOnlyList<Vec3> Positions);

/// <summary>1.6.3: a boss's escort group (guards, followers) and how many can come along.</summary>
public sealed record BossEscortInfo(string MobId, string Name, int MinCount, int MaxCount);

/// <summary>
/// 1.6.3: one boss / raider / rogue wave from the feed's "bosses" list. <see cref="SpawnChance"/> is the chance for the
/// raid; each area's chance applies once it has spawned. <see cref="SpawnTime"/> is seconds into the raid (-1 = at start).
/// </summary>
public sealed record BossSpawnInfo(
    string MobId, string Name, double SpawnChance, IReadOnlyList<BossSpawnArea> Areas, IReadOnlyList<BossEscortInfo> Escorts,
    int? SpawnTime, bool SpawnTimeRandom, string? SpawnTrigger);

/// <summary>1.6.3: an AI sniper scav spawn point.</summary>
public sealed record SniperSpot(Vec3 Position, string? Zone, string? MobId = null);

/// <summary>1.9.1: a map hazard volume (toxic pool, steam, fire, trap) from the feed's "hazards" list.</summary>
public sealed record HazardSpot(Vec3 Position, IReadOnlyList<Vec3> Outline, double? Top, double? Bottom);

public sealed record MapInfo(
    string Id, string Name, string NormalizedName, string? NameId, string? ScenePath,
    IReadOnlyList<ExtractInfo> Extracts, IReadOnlyList<TransitInfo> Transits, IReadOnlyList<SwitchInfo> Switches)
{
    public IReadOnlyList<LootContainerSpot> LootContainers { get; init; } = Array.Empty<LootContainerSpot>();
    public IReadOnlyList<LootLooseSpot> LootLoose { get; init; } = Array.Empty<LootLooseSpot>();
    public IReadOnlyList<LockSpot> Locks { get; init; } = Array.Empty<LockSpot>();
    /// <summary>1.6.3: bosses, raiders, rogues and other special waves (empty in caches written before 1.6.3).</summary>
    public IReadOnlyList<BossSpawnInfo> Bosses { get; init; } = Array.Empty<BossSpawnInfo>();
    /// <summary>1.6.3: AI sniper scav spawn points.</summary>
    public IReadOnlyList<SniperSpot> Snipers { get; init; } = Array.Empty<SniperSpot>();
    /// <summary>1.9.1: map hazard volumes (empty in caches written before 1.9.1).</summary>
    public IReadOnlyList<HazardSpot> Hazards { get; init; } = Array.Empty<HazardSpot>();
    /// <summary>Game mode of the feed this map came from.</summary>
    public string? ModeId { get; init; }
}

/// <summary>Trimmed copy of json.tarkov.dev/{mode}/maps (+ maps_en) with extracts, transits, switches, and 1.5.0 loot (loose spawns, container types, locks).</summary>
public sealed class MapFeed
{
    /// <summary>4 = 1.9.1: map hazards (for Labyrinth start-room puzzles).</summary>
    public const int CurrentSchema = 4;
    public int Schema { get; set; } = CurrentSchema;
    public string ModeId { get; set; } = "";
    public DateTimeOffset FetchedAt { get; set; }
    public List<MapInfo> Maps { get; set; } = new();
    /// <summary>1.6.3: loot container type id → name ("Jacket", "Safe", …) from data.lootContainers.</summary>
    public Dictionary<string, string> ContainerNames { get; set; } = new();

    public MapInfo? ById(string? id) => id == null ? null : Maps.FirstOrDefault(m => m.Id == id);
    public MapInfo? ByNormalizedName(string? n) => n == null ? null : Maps.FirstOrDefault(m => string.Equals(m.NormalizedName, n, StringComparison.OrdinalIgnoreCase));
    public MapInfo? ByNameId(string? n) => n == null ? null : Maps.FirstOrDefault(m => string.Equals(m.NameId, n, StringComparison.OrdinalIgnoreCase));
    public MapInfo? ByScenePath(string? p) => p == null ? null : Maps.FirstOrDefault(m => string.Equals(m.ScenePath, p, StringComparison.OrdinalIgnoreCase));

    public static MapFeed Parse(JsonDocument maps, JsonDocument? mapsEn, string modeId, DateTimeOffset now)
    {
        var tr = J.Translations(mapsEn);
        var data = J.Data(maps);
        if (J.Prop(data, "maps") is not { } rows) throw new FormatException("maps feed has no data.maps member");
        var feed = new MapFeed { ModeId = modeId, FetchedAt = now };
        foreach (var m in J.Rows(rows))
        {
            var id = J.Str(m, "id");
            var nn = J.Str(m, "normalizedName");
            if (id == null || nn == null) continue;
            var extracts = new List<ExtractInfo>();
            foreach (var e in J.Arr(m, "extracts"))
            {
                var pos = J.Vec(e, "position");
                var eid = J.Str(e, "id");
                if (pos == null || eid == null) continue;
                var raw = J.Str(e, "name") ?? eid;
                string? tItem = null; double? tCount = null;
                if (J.Prop(e, "transferItem") is { ValueKind: JsonValueKind.Object } ti)
                {
                    tItem = J.Str(ti, "item") ?? (J.Prop(ti, "item") is { ValueKind: JsonValueKind.Object } io ? J.Str(io, "id") : null);
                    tCount = J.Num(ti, "count");
                }
                var sw = J.Strs(e, "switches").ToList();
                if (sw.Count == 0 && J.Str(e, "switch") is { } one) sw.Add(one);
                extracts.Add(new ExtractInfo(eid, J.Tr(raw, tr, raw), raw, J.Str(e, "faction")?.ToLowerInvariant(), pos.Value, J.Outline(e), tItem, tCount, sw));
            }
            var transits = new List<TransitInfo>();
            foreach (var t in J.Arr(m, "transits"))
            {
                var pos = J.Vec(t, "position");
                if (pos == null) continue;
                var tid = J.Str(t, "id") ?? Guid.NewGuid().ToString("N");
                var desc = J.Str(t, "description");
                var target = J.Str(t, "map") ?? (J.Prop(t, "map") is { ValueKind: JsonValueKind.Object } mo ? J.Str(mo, "id") : null);
                transits.Add(new TransitInfo(tid, TransitLabel(J.Tr(desc, tr, "Transit")), target, pos.Value, J.Outline(t)));
            }
            var switches = new List<SwitchInfo>();
            foreach (var s in J.Arr(m, "switches"))
            {
                var sid = J.Str(s, "id");
                if (sid == null) continue;
                var sname = J.Str(s, "name");
                switches.Add(new SwitchInfo(sid, J.Tr(sname, tr, sname ?? "Switch"), J.Vec(s, "position")));
            }
            var containers = new List<LootContainerSpot>();
            foreach (var c in J.Arr(m, "lootContainers"))
            {
                var pos = J.Vec(c, "position");
                var typeId = J.Id(c, "lootContainer") ?? J.Str(c, "lootContainer");
                if (pos == null || typeId == null) continue;
                containers.Add(new LootContainerSpot(typeId, pos.Value));
            }
            var loose = new List<LootLooseSpot>();
            foreach (var l in J.Arr(m, "lootLoose"))
            {
                var pos = J.Vec(l, "position");
                var ids = J.Ids(l, "items");
                if (pos == null || ids.Count == 0) continue;
                loose.Add(new LootLooseSpot(ids, pos.Value));
            }
            var locks = new List<LockSpot>();
            foreach (var k in J.Arr(m, "locks"))
            {
                var pos = J.Vec(k, "position");
                var keyId = J.Id(k, "key") ?? J.Str(k, "key");
                if (pos == null || keyId == null) continue;
                locks.Add(new LockSpot(keyId, pos.Value, J.Str(k, "name") ?? J.Str(k, "lockName"), J.Str(k, "lockType"), J.Bool(k, "needsPower")));
            }
            var bosses = ParseBosses(m, tr);
            var snipers = ParseSnipers(m, bosses);
            var hazards = new List<HazardSpot>();
            foreach (var h in J.Arr(m, "hazards"))
            {
                var pos = J.Vec(h, "position");
                if (pos == null) continue;
                hazards.Add(new HazardSpot(pos.Value, J.Outline(h), J.Num(h, "top"), J.Num(h, "bottom")));
            }
            var nameKey = J.Str(m, "name");
            feed.Maps.Add(new MapInfo(id, J.Tr(nameKey, tr, Pretty(nn)), nn, J.Str(m, "nameId"), J.Str(m, "scenePath"), extracts, transits, switches) { LootContainers = containers, LootLoose = loose, Locks = locks, Bosses = bosses, Snipers = snipers, Hazards = hazards, ModeId = modeId });
        }
        if (feed.Maps.Count == 0) throw new FormatException("maps feed contained no maps");
        if (J.Prop(data, "lootContainers") is { } lc)
            foreach (var c in J.Rows(lc))
                if (J.Str(c, "id") is { } cid)
                {
                    var fallback = J.Str(c, "normalizedName") is { } cn ? Pretty(cn) : "Container";
                    var key = J.Str(c, "name");
                    // an untranslated "{id} Name" key is never shown as a name
                    feed.ContainerNames[cid] = key != null && !tr.ContainsKey(key) && key.EndsWith(" Name", StringComparison.Ordinal) ? fallback : J.Tr(key, tr, fallback);
                }
        return feed;
    }

    /// <summary>Readable label while tarkov.dev has no translation for the Woods → End of the Line transits.</summary>
    public static string TransitLabel(string description) =>
        System.Text.RegularExpressions.Regex.IsMatch(description, @"^tr_woods_eol_\d+_DESC$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            ? "Transit to End of the Line" : description;

    /// <summary>Bosses with translated names; an area with no positions borrows the map's spawn points of the same zone.</summary>
    private static List<BossSpawnInfo> ParseBosses(JsonElement m, IReadOnlyDictionary<string, string> tr)
    {
        var zones = new Dictionary<string, List<Vec3>>(StringComparer.Ordinal);
        foreach (var s in J.Arr(m, "spawns"))
            if (J.Str(s, "zoneName") is { } z && J.Vec(s, "position") is { } sp && J.Strs(s, "categories").Contains("boss"))
                (zones.TryGetValue(z, out var l) ? l : zones[z] = new List<Vec3>()).Add(sp);
        var list = new List<BossSpawnInfo>();
        foreach (var b in J.Arr(m, "bosses"))
        {
            var mob = J.Id(b, "mob") ?? J.Id(b, "boss") ?? J.Str(b, "name");
            if (string.IsNullOrWhiteSpace(mob)) continue;
            var areas = new List<BossSpawnArea>();
            foreach (var a in J.Arr(b, "spawnLocations"))
            {
                var key = J.Str(a, "spawnKey") ?? J.Str(a, "name");
                if (key == null) continue;
                var pos = J.Arr(a, "positions").Select(p => VecOf(p)).Where(p => p != null).Select(p => p!.Value).ToList();
                if (pos.Count == 0 && zones.TryGetValue(key, out var zp)) pos = zp.ToList();
                areas.Add(new BossSpawnArea(key, J.Tr(J.Str(a, "name") ?? key, tr, key), Math.Clamp(J.Num(a, "chance") ?? 0, 0, 1), pos));
            }
            var escorts = new List<BossEscortInfo>();
            foreach (var e in J.Arr(b, "escorts"))
            {
                var em = J.Id(e, "mob") ?? J.Id(e, "boss") ?? J.Str(e, "name");
                if (em == null) continue;
                var counts = J.Arr(e, "amount").Select(x => (c: (int)(J.Num(x, "count") ?? 0), p: J.Num(x, "chance") ?? 1)).Where(x => x.p > 0).Select(x => x.c).ToList();
                if (counts.Count == 0 || counts.Max() <= 0) continue;
                escorts.Add(new BossEscortInfo(em, MobName(em, tr), counts.Min(), counts.Max()));
            }
            var time = J.Num(b, "spawnTime") is { } st ? (int?)st : null;
            list.Add(new BossSpawnInfo(mob, MobName(mob, tr), Math.Clamp(J.Num(b, "spawnChance") ?? 0, 0, 1), areas, escorts,
                time, J.Bool(b, "spawnTimeRandom"), J.Str(b, "spawnTrigger")));
        }
        return list;
    }

    /// <summary>AI sniper scav spawns (categories bot + sniper, scav side; player sniper spawns on Ground Zero are not snipers).</summary>
    private static List<SniperSpot> ParseSnipers(JsonElement m, IReadOnlyList<BossSpawnInfo> bosses)
    {
        var list = new List<SniperSpot>();
        foreach (var s in J.Arr(m, "spawns"))
        {
            var cats = J.Strs(s, "categories").ToList();
            if (!cats.Contains("sniper") || !cats.Contains("bot") || cats.Contains("player")) continue;
            var sides = J.Strs(s, "sides").ToList();
            if (sides.Count > 0 && !sides.Contains("scav") && !sides.Contains("all")) continue;
            if (J.Vec(s, "position") is { } p) list.Add(new SniperSpot(p, J.Str(s, "zoneName")));
        }
        foreach (var b in bosses.Where(b => Danger.BossAreas.Classify(b.MobId) == Danger.DangerKind.Sniper))
            foreach (var a in b.Areas)
                foreach (var p in a.Positions) list.Add(new SniperSpot(p, a.Key, b.MobId == "untarSniper" ? b.MobId : null));
        var nn = J.Str(m, "normalizedName");
        if (nn != null && Danger.BossAreas.ExtraSnipers.TryGetValue(nn, out var extra)) list.AddRange(extra);
        return list;
    }

    private static Vec3? VecOf(JsonElement p) =>
        J.Num(p, "x") is { } x && J.Num(p, "y") is { } y && J.Num(p, "z") is { } z ? new Vec3(x, y, z) : null;

    /// <summary>maps_en carries boss names under the mob id ("bossBully" → "Reshala"); a few groups have no translation.</summary>
    public static string MobName(string mob, IReadOnlyDictionary<string, string> tr)
    {
        if (tr.TryGetValue(mob, out var t) && !string.IsNullOrWhiteSpace(t)) return t.Trim();
        return Danger.BossAreas.FallbackName(mob);
    }

    public static string Pretty(string normalized) =>
        string.Join(' ', normalized.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
}
