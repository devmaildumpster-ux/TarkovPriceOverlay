using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Loot;

public enum LootKind
{
    /// <summary>A loose world spawn that lists this item among the things that can appear there (not guaranteed).</summary>
    LooseSpawn,
    /// <summary>A locked door or room that this key (the searched item) opens.</summary>
    LockedByKey,
    /// <summary>A container of this type (Jacket, Safe, …). Not a specific item's loot table — the API has no item-to-container map.</summary>
    ContainerType,
}

public sealed record LootHit(
    LootKind Kind,
    string MapId,
    string MapName,
    string MapNormalizedName,
    Vec3 Position,
    string Label,
    string Detail);

public sealed record LootMapSummary(string MapName, string MapNormalizedName, int Loose, int Locks, int Containers)
{
    public int Total => Loose + Locks + Containers;
}

public sealed record LootSearchResult(
    string Query,
    string? ItemId,
    string? ItemName,
    IReadOnlyList<LootHit> OnThisMap,
    IReadOnlyList<LootMapSummary> OtherMaps,
    string Summary);

public sealed record LootSuggestion(string Id, string Name, string? ShortName);

/// <summary>
/// Finds possible spawn / lock / container-type positions from the tarkov.dev maps feed. The feed does not include
/// per-item container loot tables, so a searched item is only marked at <see cref="LootKind.LooseSpawn"/> spots that
/// list it and at <see cref="LootKind.LockedByKey"/> spots when the item is the key. Container positions are shown
/// only when the query itself is a container type (Jacket, Safe, Dead Scav, …).
/// </summary>
public static class LootFinder
{
    public const string LooseDetail = "Possible loose spawn — this item can appear here, among others. Not a guaranteed spawn.";
    public const string LockDetailPrefix = "Locked room or door opened by ";
    public const string ContainerDetail = "Container type location from tarkov.dev. This is where that kind of container can appear, not a loot table for a specific item.";

    /// <summary>Case-insensitive name / short-name / id lookup. Exact name or short name wins over a unique contains.</summary>
    public static LootSuggestion? Resolve(string query, IReadOnlyList<LootSuggestion> catalog)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0 || catalog.Count == 0) return null;
        bool Eq(string? s) => s != null && s.Equals(q, StringComparison.OrdinalIgnoreCase);
        var exact = catalog.FirstOrDefault(c => Eq(c.Id) || Eq(c.Name) || Eq(c.ShortName));
        if (exact != null) return exact;
        var hits = catalog.Where(c =>
            (c.Name != null && c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
            (c.ShortName != null && c.ShortName.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    public static IReadOnlyList<LootSuggestion> Suggest(string query, IReadOnlyList<LootSuggestion> catalog, int limit = 12)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return Array.Empty<LootSuggestion>();
        int Score(LootSuggestion c)
        {
            if (c.Name.Equals(q, StringComparison.OrdinalIgnoreCase) || (c.ShortName != null && c.ShortName.Equals(q, StringComparison.OrdinalIgnoreCase))) return 0;
            if (c.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) || (c.ShortName != null && c.ShortName.StartsWith(q, StringComparison.OrdinalIgnoreCase))) return 1;
            if (c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (c.ShortName != null && c.ShortName.Contains(q, StringComparison.OrdinalIgnoreCase))) return 2;
            return 99;
        }
        return catalog.Select(c => (c, s: Score(c))).Where(x => x.s < 99).OrderBy(x => x.s).ThenBy(x => x.c.Name, StringComparer.OrdinalIgnoreCase).Select(x => x.c).DistinctBy(c => c.Id).Take(limit).ToList();
    }

    public static LootSearchResult Search(MapFeed feed, string query, string? currentMapNormalizedName, IReadOnlyList<LootSuggestion> catalog)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return new LootSearchResult(q, null, null, Array.Empty<LootHit>(), Array.Empty<LootMapSummary>(), "Type an item name to mark possible spawns on this map.");

        var item = Resolve(q, catalog);
        var containerTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A query matches a container type when it resolves to a type id present on the maps, or the type's display name contains / equals the query.
        foreach (var m in feed.Maps)
            foreach (var c in m.LootContainers)
                if (MatchesContainer(c, q, item, catalog))
                    containerTypes.Add(c.TypeId);

        var allHits = new List<LootHit>();
        foreach (var m in feed.Maps)
        {
            if (item != null)
            {
                foreach (var loose in m.LootLoose)
                {
                    if (!loose.ItemIds.Contains(item.Id, StringComparer.OrdinalIgnoreCase)) continue;
                    allHits.Add(new LootHit(LootKind.LooseSpawn, m.Id, m.Name, m.NormalizedName, loose.Position,
                        item.ShortName ?? item.Name, LooseDetail));
                }
                foreach (var lk in m.Locks)
                {
                    if (!string.Equals(lk.KeyId, item.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    var keyName = item.ShortName ?? item.Name;
                    allHits.Add(new LootHit(LootKind.LockedByKey, m.Id, m.Name, m.NormalizedName, lk.Position,
                        string.IsNullOrWhiteSpace(lk.Name) ? $"Locked · {keyName}" : lk.Name,
                        LockDetailPrefix + keyName + "."));
                }
            }
            foreach (var c in m.LootContainers)
            {
                if (!containerTypes.Contains(c.TypeId)) continue;
                var typeName = NameOf(c.TypeId, catalog) ?? c.TypeId;
                allHits.Add(new LootHit(LootKind.ContainerType, m.Id, m.Name, m.NormalizedName, c.Position,
                    typeName, ContainerDetail));
            }
        }

        bool Here(LootHit h) => currentMapNormalizedName != null && string.Equals(h.MapNormalizedName, currentMapNormalizedName, StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<LootHit> onMap = currentMapNormalizedName == null ? (IReadOnlyList<LootHit>)Array.Empty<LootHit>() : allHits.Where(Here).ToList();
        var other = allHits.Where(h => !Here(h))
            .GroupBy(h => (h.MapName, h.MapNormalizedName))
            .Select(g => new LootMapSummary(
                g.Key.MapName, g.Key.MapNormalizedName,
                g.Count(x => x.Kind == LootKind.LooseSpawn),
                g.Count(x => x.Kind == LootKind.LockedByKey),
                g.Count(x => x.Kind == LootKind.ContainerType)))
            .OrderByDescending(s => s.Total).ThenBy(s => s.MapName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string label = item?.Name ?? (containerTypes.Count > 0 ? (NameOf(containerTypes.First(), catalog) ?? q) : q);
        string summary;
        if (item == null && containerTypes.Count == 0)
            summary = $"No item or container type matched “{q}”. Try a more complete name (autocomplete lists known names).";
        else if (currentMapNormalizedName == null)
            summary = $"{label}: {allHits.Count} marked location(s) across {CountMaps(allHits)} map(s). Pick a map to draw them.";
        else if (onMap.Count == 0 && other.Count == 0)
            summary = $"{label}: tarkov.dev lists no loose spawns or matching locks on any map. Container loot tables are not in the API, so jackets, safes and similar are only shown when you search the container type itself.";
        else if (onMap.Count == 0)
            summary = $"{label}: none on this map. Also: {FormatOthers(other)}.";
        else
            summary = $"{label}: {Describe(onMap)} on this map." + (other.Count > 0 ? " Also: " + FormatOthers(other) + "." : "");

        return new LootSearchResult(q, item?.Id, item?.Name, onMap, other, summary);
    }

    /// <summary>Catalog entries derived only from the maps feed (loose item ids, keys, container types) plus extras.</summary>
    public static List<LootSuggestion> CatalogFrom(MapFeed feed, Func<string, string?>? resolveName, IEnumerable<LootSuggestion>? extras = null)
    {
        var list = new List<LootSuggestion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string id, string? fallback)
        {
            if (!seen.Add(id)) return;
            var name = resolveName?.Invoke(id) ?? fallback ?? id;
            list.Add(new LootSuggestion(id, name, null));
        }
        foreach (var m in feed.Maps)
        {
            foreach (var loose in m.LootLoose)
                foreach (var id in loose.ItemIds) Add(id, null);
            foreach (var lk in m.Locks) Add(lk.KeyId, lk.Name);
            foreach (var c in m.LootContainers) Add(c.TypeId, null);
        }
        if (extras != null)
            foreach (var e in extras)
                if (seen.Add(e.Id)) list.Add(e);
        return list;
    }

    private static bool MatchesContainer(LootContainerSpot c, string q, LootSuggestion? item, IReadOnlyList<LootSuggestion> catalog)
    {
        if (item != null && string.Equals(item.Id, c.TypeId, StringComparison.OrdinalIgnoreCase)) return true;
        var name = NameOf(c.TypeId, catalog);
        if (name != null && (name.Equals(q, StringComparison.OrdinalIgnoreCase) || name.Contains(q, StringComparison.OrdinalIgnoreCase))) return true;
        return c.TypeId.Equals(q, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NameOf(string id, IReadOnlyList<LootSuggestion> catalog) =>
        catalog.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } hit ? (hit.ShortName ?? hit.Name) : null;

    private static int CountMaps(IReadOnlyList<LootHit> hits) => hits.Select(h => h.MapId).Distinct().Count();

    private static string Describe(IReadOnlyList<LootHit> hits)
    {
        int loose = hits.Count(h => h.Kind == LootKind.LooseSpawn);
        int locks = hits.Count(h => h.Kind == LootKind.LockedByKey);
        int boxes = hits.Count(h => h.Kind == LootKind.ContainerType);
        var parts = new List<string>();
        if (loose > 0) parts.Add($"{loose} possible loose spawn(s)");
        if (locks > 0) parts.Add($"{locks} lock(s) this key opens");
        if (boxes > 0) parts.Add($"{boxes} container-type location(s)");
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    private static string FormatOthers(IReadOnlyList<LootMapSummary> other) =>
        string.Join(", ", other.Take(8).Select(s => $"{s.MapName} ({s.Total})")) + (other.Count > 8 ? "…" : "");
}
