using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Docs;

/// <summary>
/// One document spawn: the exact position comes from tarkov.dev (game coordinates, so it lines up with exits and quests
/// on every map style). <see cref="Marker"/> is the matching community spot with its screenshot when the two could be
/// paired with confidence; otherwise <see cref="SameTypeOnMap"/> lists that map's screenshots of the same document type.
/// </summary>
public sealed record DocSpawnSpot(Vec3 Position, IReadOnlyList<DocKind> Kinds, DocsMapMarker? Marker, double? ErrorMeters, IReadOnlyList<DocsMapMarker> SameTypeOnMap)
{
    public int? Season { get; init; }
    public string Label => string.Join(" + ", Kinds.Select(k => DocumentKinds.Info(k).Name))
        + (Season is 1 ? " · Season 1 (archived pass)" : Season is 2 ? " · Season 2" : "");
}

public sealed record DocSpawnSet(string MapNormalizedName, string? SiteMapId, IReadOnlyList<DocSpawnSpot> Spots, int Matched, string Note)
{
    public int? Season { get; init; }
    public static DocSpawnSet Empty(string map, string note) => new(map, null, Array.Empty<DocSpawnSpot>(), 0, note);
}

public static class DocumentSpawns
{
    /// <summary>Loose-loot spots on this map that can roll a Battle Pass document (in tarkov.dev's order).</summary>
    public static List<(Vec3 Position, IReadOnlyList<DocKind> Kinds)> FromMap(MapInfo? info, int? season = null)
    {
        var list = new List<(Vec3, IReadOnlyList<DocKind>)>();
        if (info == null) return list;
        foreach (var spot in info.LootLoose)
        {
            var kinds = spot.ItemIds.Where(id => season == null || DocumentKinds.SeasonOf(id) == season).Select(DocumentKinds.ForItem).Where(k => k != null).Select(k => k!.Kind).Distinct().OrderBy(k => k).ToList();
            if (kinds.Count > 0) list.Add((spot.Position, kinds));
        }
        return list;
    }

    /// <summary>
    /// Season 2 by default, using only tarkov.dev's Season 2 positions. Community Season 2 markers are pixels on that
    /// site's pictures and are never turned into guessed game positions. Season 1 is shown only for the archived pass.
    /// </summary>
    public static DocSpawnSet BuildSeason(MapInfo? info, DocsMapLoad? load, bool archivedSeason1)
    {
        if (info == null) return DocSpawnSet.Empty("", "Map data not loaded yet.");
        int season = archivedSeason1 ? 1 : 2;
        var site = archivedSeason1 ? load?.Maps : load?.Season2;
        if (!archivedSeason1 && FromMap(info, 2).Count == 0)
        {
            var siteId = DocsMapData.SiteMapIdFor(info.NormalizedName);
            var community = siteId == null ? null : site?.FirstOrDefault(m => string.Equals(m.Id, siteId, StringComparison.OrdinalIgnoreCase));
            string note = "Season 2 document spots not published by tarkov.dev yet.";
            if (community is { Markers.Count: > 0 })
                note += $" tarkovdocsmap.com lists {community.Markers.Count} Season 2 spots for this map (not drawn: no game coordinates).";
            note += " For the archived pass, turn on Layers → Season 1 (archived pass).";
            return new DocSpawnSet(info.NormalizedName, siteId, Array.Empty<DocSpawnSpot>(), 0, note) { Season = 2 };
        }
        var set = BuildCore(info, site, null, season);
        string label = archivedSeason1 ? "Season 1 (archived pass)" : "Season 2";
        return set with { Season = season, Note = label + ": " + set.Note, Spots = set.Spots.Select(s => s with { Season = season }).ToList() };
    }

    /// <summary>Kinds filter: null or empty = every type.</summary>
    public static DocSpawnSet Build(MapInfo? info, IReadOnlyList<DocsMapMap>? site, IReadOnlySet<DocKind>? kinds = null) =>
        BuildCore(info, site, kinds, null);

    private static DocSpawnSet BuildCore(MapInfo? info, IReadOnlyList<DocsMapMap>? site, IReadOnlySet<DocKind>? kinds, int? season)
    {
        var name = info?.NormalizedName ?? "";
        if (info == null) return DocSpawnSet.Empty(name, "Map data not loaded yet.");
        var spawns = FromMap(info, season);
        if (kinds is { Count: > 0 }) spawns = spawns.Where(s => s.Kinds.Any(kinds.Contains)).ToList();
        var siteId = DocsMapData.SiteMapIdFor(info.NormalizedName);
        var siteMap = siteId == null ? null : site?.FirstOrDefault(m => string.Equals(m.Id, siteId, StringComparison.OrdinalIgnoreCase));
        if (spawns.Count == 0)
            return DocSpawnSet.Empty(name, siteMap is { Markers.Count: > 0 }
                ? $"tarkov.dev has no document positions for this map yet (tarkovdocsmap.com lists {siteMap.Markers.Count} spots, but without game coordinates they can't be placed)."
                : "No Battle Pass document spawns on this map.");

        var matched = new Dictionary<int, DocMatch>();
        string note;
        if (siteMap == null)
            note = site == null ? "Screenshots not loaded (tarkovdocsmap.com unavailable)." : "tarkovdocsmap.com has no page for this map.";
        else
        {
            var r = DocSpawnMatcher.Match(spawns, siteMap.Markers);
            foreach (var m in r.Matches) matched[m.SpawnIndex] = m;
            note = r.Note;
        }
        var spots = new List<DocSpawnSpot>();
        for (int i = 0; i < spawns.Count; i++)
        {
            var (pos, k) = spawns[i];
            var sameType = siteMap?.Markers.Where(m => m.Kinds.Any(k.Contains)).ToList() ?? new List<DocsMapMarker>();
            spots.Add(matched.TryGetValue(i, out var m)
                ? new DocSpawnSpot(pos, k, m.Marker, m.ErrorMeters, sameType)
                : new DocSpawnSpot(pos, k, null, null, sameType));
        }
        return new DocSpawnSet(name, siteId, spots, matched.Count, $"{spots.Count} document spawns (tarkov.dev) · {note}");
    }
}
