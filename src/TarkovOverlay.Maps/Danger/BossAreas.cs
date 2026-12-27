using System.Globalization;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Danger;

public enum DangerKind
{
    /// <summary>Named bosses (Reshala, Killa, Cultist Priest, …).</summary>
    Boss,
    /// <summary>Raiders, Rogues, Black Division, VSRF and other armed groups.</summary>
    Group,
    /// <summary>AI sniper scavs.</summary>
    Sniper,
}

/// <summary>One boss / group that can spawn at a <see cref="DangerSpot"/>. Chances are 0–1; MapChance is per wave.</summary>
public sealed record DangerEntry(
    string MobId, string Name, DangerKind Kind, double MinMapChance, double MaxMapChance, double AreaChance,
    int Waves, string? When, IReadOnlyList<string> Escorts)
{
    /// <summary>Other areas this boss can use that tarkov.dev has no map position for ("Dorms 33%").</summary>
    public IReadOnlyList<string> UnplacedAreas { get; init; } = Array.Empty<string>();
}

/// <summary>A drawn danger marker: a cluster of nearby spawn points of one zone, or one sniper spot.</summary>
public sealed record DangerSpot(string Zone, string AreaName, Vec3 Position, DangerKind Kind, IReadOnlyList<DangerEntry> Entries, int Points);

/// <summary>
/// 1.6.3: boss areas and sniper scav spots from json.tarkov.dev's maps feed. Builds the markers (spawn points clustered so a
/// zone reads as one marker), and the hover text: who, chance for the raid, chance for this area once spawned, when, escorts.
/// </summary>
public static class BossAreas
{
    /// <summary>Spawn points of one zone closer than this (metres, horizontal) share a marker.</summary>
    public const double ClusterRadius = 30;
    public const double SniperClusterRadius = 8;

    /// <summary>The Cultist Priest and his cultists only come out at night.</summary>
    public const string CultistWindow = "Night raids only (22:00–07:00 in-game)";

    /// <summary>
    /// Terminal's sniper scav spots are not in the API's spawn list. Positions from the-hideout/tarkov-dev
    /// src/data/maps_static.json (MIT licensed).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<SniperSpot>> ExtraSnipers = new Dictionary<string, IReadOnlyList<SniperSpot>>(StringComparer.OrdinalIgnoreCase)
    {
        ["terminal"] = new[]
        {
            new SniperSpot(new Vec3(292.88, -58.74, -314.57), "Top left"),
            new SniperSpot(new Vec3(69.29, -58.94, -533.51), "Top right"),
            new SniperSpot(new Vec3(193.4, -58.66, 272.25), "Bottom left"),
            new SniperSpot(new Vec3(-379.07, -58.81, 332.7), "Bottom right"),
        },
    };

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["PmcBot"] = "Raiders", ["pmcBotBlackDiv"] = "Black Division raiders", ["ExUsec"] = "Rogues", ["exUsecFree"] = "Rogues",
        ["Sentry"] = "Rogue sentries", ["blackDivision"] = "Black Division", ["vsRF"] = "VSRF", ["vsRFSniper"] = "VSRF sniper",
        ["bossBullyBlackDiv"] = "Reshala (Black Division)", ["bossWedge"] = "Wedge", ["bossWedgeLab"] = "Wedge",
        ["bossKillaAgro"] = "Killa", ["bossTagillaAgro"] = "Tagilla", ["bossBoarSniper"] = "Kaban's sniper",
        ["sectantPriest"] = "Cultist Priest", ["sectantWarrior"] = "Cultists", ["infectedTagilla"] = "Infected Tagilla",
        ["followerBully"] = "Reshala guard", ["followerKojaniy"] = "Shturman guard", ["followerSanitar"] = "Sanitar guard",
        ["followerBoar"] = "Kaban guard", ["followerBoarClose1"] = "Basmach", ["followerBoarClose2"] = "Gus",
        ["followerGluharAssault"] = "Glukhar assault guard", ["followerGluharScout"] = "Glukhar scout", ["followerGluharSecurity"] = "Glukhar security",
        ["followerBigPipe"] = "Big Pipe", ["followerBirdEye"] = "Birdeye", ["followerZryachiy"] = "Zryachiy guard",
        ["pmcUSEC"] = "USEC", ["pmcBEAR"] = "BEAR",
        ["untarPatrolman"] = "UNTAR Patrolman", ["untarQRF"] = "UNTAR QRF", ["untarSecurity"] = "UNTAR Security", ["untarSniper"] = "UNTAR Sniper",
    };

    private static readonly HashSet<string> Groups = new(StringComparer.Ordinal)
        { "PmcBot", "pmcBotBlackDiv", "ExUsec", "exUsecFree", "Sentry", "blackDivision", "vsRF", "untarPatrolman", "untarQRF", "untarSecurity" };

    private static readonly HashSet<string> Snipers = new(StringComparer.Ordinal) { "vsRFSniper", "marksman", "untarSniper" };

    /// <summary>Which layer a mob belongs to; null for ordinary PMCs, scavs and infected (not drawn).</summary>
    public static DangerKind? Classify(string mobId)
    {
        if (Snipers.Contains(mobId)) return DangerKind.Sniper;
        if (Groups.Contains(mobId)) return DangerKind.Group;
        if (mobId is "sectantPriest" or "infectedTagilla") return DangerKind.Boss;
        if (mobId.StartsWith("boss", StringComparison.Ordinal) && mobId != "bossTest") return DangerKind.Boss;
        return null;
    }

    /// <summary>A readable name for a mob id that maps_en does not translate ("followerGluharScout" → "Gluhar Scout").</summary>
    public static string FallbackName(string mob)
    {
        if (Names.TryGetValue(mob, out var n)) return n;
        var s = mob;
        foreach (var p in new[] { "follower", "boss" })
            if (s.StartsWith(p, StringComparison.Ordinal) && s.Length > p.Length) { s = s[p.Length..]; break; }
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1])) sb.Append(' ');
            sb.Append(i == 0 ? char.ToUpperInvariant(s[i]) : s[i]);
        }
        return sb.ToString();
    }

    /// <summary>Spawn timing in words, or null for "at raid start, always".</summary>
    public static string? When(BossSpawnInfo b)
    {
        var parts = new List<string>();
        if (b.MobId is "sectantPriest" or "sectantWarrior") parts.Add(CultistWindow);
        if (!string.IsNullOrWhiteSpace(b.SpawnTrigger))
            parts.Add(b.SpawnTrigger.Contains("lever", StringComparison.OrdinalIgnoreCase) || b.SpawnTrigger.Contains("switch", StringComparison.OrdinalIgnoreCase)
                ? "after a switch / lever is used" : "after an in-raid trigger");
        if (b.SpawnTime is >= 9000) parts.Add("event / trigger spawn only");
        else if (b.SpawnTime is > 0 and var t) parts.Add(string.Create(CultureInfo.InvariantCulture, $"~{Math.Max(1, (int)Math.Round(t / 60.0))} min into the raid"));
        else if (b.SpawnTimeRandom) parts.Add("random time during the raid");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    public static string Percent(double p) => p <= 0 ? "0%" : p >= 0.995 ? "100%" : p < 0.01 ? "<1%" : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(p * 100):0}%");

    /// <summary>Bosses / groups that can spawn on the map but have no spawn area in the feed (Partisan roams the map).</summary>
    public static IReadOnlyList<BossSpawnInfo> Roaming(MapInfo map) =>
        map.Bosses.Where(b => Classify(b.MobId) is DangerKind.Boss or DangerKind.Group && b.SpawnChance > 0)
            .GroupBy(b => b.Name)
            .Where(g => g.All(b => b.Areas.All(a => a.Positions.Count == 0 || a.Chance <= 0))) // a name drawn anywhere is not "roaming"
            .Select(g => g.OrderByDescending(b => b.SpawnChance).First()).ToList();

    /// <summary>Boss / group spots (when <paramref name="bosses"/>) and sniper spots (when <paramref name="snipers"/>) for one map.</summary>
    public static IReadOnlyList<DangerSpot> Build(MapInfo map, bool bosses, bool snipers)
    {
        var res = new List<DangerSpot>();
        if (bosses)
        {
            // zone → (entries, points)
            var zones = new Dictionary<string, (string Name, List<(BossSpawnInfo B, BossSpawnArea A)> Waves, List<Vec3> Points)>(StringComparer.Ordinal);
            foreach (var b in map.Bosses)
            {
                var kind = Classify(b.MobId);
                if (kind is not (DangerKind.Boss or DangerKind.Group) || b.SpawnChance <= 0) continue;
                foreach (var a in b.Areas)
                {
                    if (a.Positions.Count == 0 || a.Chance <= 0) continue;
                    if (!zones.TryGetValue(a.Key, out var z)) zones[a.Key] = z = (a.Name, new(), new());
                    z.Waves.Add((b, a));
                    foreach (var p in a.Positions)
                        if (!z.Points.Any(q => Dist2D(q, p) < 0.5 && Math.Abs(q.Y - p.Y) < 0.5)) z.Points.Add(p);
                }
            }
            foreach (var (key, z) in zones.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var entries = z.Waves.GroupBy(w => w.B.Name).Select(g =>
                {
                    var first = g.First().B;
                    var escorts = g.SelectMany(w => w.B.Escorts).GroupBy(e => e.Name)
                        .Select(eg => $"{eg.Key} ×{Range(eg.Min(e => e.MinCount), eg.Max(e => e.MaxCount))}").ToList();
                    var whens = g.Select(w => When(w.B)).Where(w => w != null).Distinct().ToList();
                    var unplaced = g.SelectMany(w => w.B.Areas).Where(a => a.Positions.Count == 0 && a.Chance > 0)
                        .GroupBy(a => a.Name).Select(ag => $"{ag.Key} {Percent(ag.Max(a => a.Chance))}").ToList();
                    return new DangerEntry(first.MobId, g.Key, Classify(first.MobId)!.Value,
                        g.Min(w => w.B.SpawnChance), g.Max(w => w.B.SpawnChance), g.Max(w => w.A.Chance), g.Count(),
                        whens.Count == 0 ? null : string.Join(" / ", whens), escorts) { UnplacedAreas = unplaced };
                }).OrderBy(e => e.Kind).ThenByDescending(e => e.MaxMapChance).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
                var kind = entries.Any(e => e.Kind == DangerKind.Boss) ? DangerKind.Boss : DangerKind.Group;
                foreach (var c in Cluster(z.Points, ClusterRadius))
                    res.Add(new DangerSpot(key, z.Name, Centroid(c), kind, entries, c.Count));
            }
        }
        if (snipers)
        {
            foreach (var c in Cluster(map.Snipers.Select(s => s.Position).ToList(), SniperClusterRadius))
            {
                var zone = map.Snipers.First(s => c.Contains(s.Position)).Zone ?? "";
                var here = map.Snipers.Where(s => c.Contains(s.Position)).ToList();
                var entries = here.Select(s => s.MobId ?? "marksman").Distinct()
                    .Select(id => new DangerEntry(id, id == "marksman" ? "Sniper scav" : FallbackName(id), DangerKind.Sniper, 1, 1, 1, 1, null, Array.Empty<string>())).ToArray();
                res.Add(new DangerSpot(zone, SniperArea(zone), Centroid(c), DangerKind.Sniper, entries, c.Count));
            }
        }
        return res;
    }

    /// <summary>"ZoneSnipeBuilding" → "Snipe Building"; the static Terminal names are already readable.</summary>
    public static string SniperArea(string zone)
    {
        if (string.IsNullOrWhiteSpace(zone)) return "Sniper scav spot";
        var z = zone.StartsWith("Zone", StringComparison.Ordinal) ? zone[4..] : zone;
        return FallbackName(z.TrimStart('_'));
    }

    /// <summary>The hover text for a spot (title is the area name).</summary>
    public static string Describe(DangerSpot spot, IReadOnlyList<BossSpawnInfo>? roaming = null)
    {
        var lines = new List<string>();
        if (spot.Kind == DangerKind.Sniper)
        {
            string who = spot.Entries.Any(e => e.MobId == "untarSniper")
                ? string.Join(" / ", spot.Entries.Select(e => e.MobId == "marksman" ? "AI sniper scav" : e.Name)) + " spawn"
                : "AI sniper scav spawn";
            lines.Add(who + (spot.Points > 1 ? $" ({spot.Points} points here)" : ""));
            lines.Add("Usually present every raid; watch long sightlines from here.");
            return string.Join("\n", lines);
        }
        foreach (var e in spot.Entries)
        {
            var chance = e.MinMapChance == e.MaxMapChance ? Percent(e.MaxMapChance) : $"{Percent(e.MinMapChance)}–{Percent(e.MaxMapChance)}";
            var head = e.Waves > 1 ? $"{e.Name}: {chance} per wave ({e.Waves} waves)" : $"{e.Name}: {chance} per raid";
            if (e.AreaChance < 0.995) head += $" · {Percent(e.AreaChance)} here if spawned";
            lines.Add(head);
            if (e.When != null) lines.Add("   " + e.When);
            if (e.Escorts.Count > 0) lines.Add("   with " + string.Join(", ", e.Escorts));
            if (e.UnplacedAreas.Count > 0) lines.Add("   also " + string.Join(", ", e.UnplacedAreas) + " (no map position in tarkov.dev)");
        }
        if (roaming is { Count: > 0 })
            lines.Add("Also on this map (no fixed area): " + string.Join(", ", roaming.Select(r => $"{r.Name} {Percent(r.SpawnChance)}")));
        return string.Join("\n", lines);
    }

    private static string Range(int a, int b) => a == b ? a.ToString(CultureInfo.InvariantCulture) : $"{a}–{b}";

    private static double Dist2D(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>Greedy single-link clustering on the horizontal plane (points within <paramref name="radius"/> of any member join).</summary>
    public static List<List<Vec3>> Cluster(IReadOnlyList<Vec3> pts, double radius)
    {
        var left = pts.ToList();
        var res = new List<List<Vec3>>();
        while (left.Count > 0)
        {
            var c = new List<Vec3> { left[0] };
            left.RemoveAt(0);
            for (int i = 0; i < c.Count; i++)
                for (int j = left.Count - 1; j >= 0; j--)
                    if (Dist2D(c[i], left[j]) <= radius) { c.Add(left[j]); left.RemoveAt(j); }
            res.Add(c);
        }
        return res;
    }

    private static Vec3 Centroid(List<Vec3> c) => new(c.Average(p => p.X), c.Average(p => p.Y), c.Average(p => p.Z));
}
