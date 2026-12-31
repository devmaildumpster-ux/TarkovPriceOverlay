using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Local;

/// <summary>Where a marker sits relative to the floor currently shown.</summary>
public enum FloorSide
{
    /// <summary>No usable height or floor data: draw the marker normally.</summary>
    Unknown,
    Same,
    Below,
    Above,
}

/// <summary>
/// Floor-aware map markers. Point markers (loot, containers, keys, locks, extracts, spawns) on another floor stay
/// visible but are dimmed and get an up or down arrow. Store and location name labels are shown only on a floor
/// they belong to; labels without height data stay visible.
/// </summary>
public static class FloorAwareness
{
    /// <summary>Vertical order of a generated floor. Surface uses the ground-level floor it corresponds to.</summary>
    public static double Rank(LocalMap map, LocalMapLayer layer)
    {
        if (!layer.IsSurface) return layer.PlayerYMin;
        return GroundEquivalent(map)?.PlayerYMin ?? layer.PlayerYMin;
    }

    /// <summary>
    /// The generated floor that matches the surface picture's ground level.
    /// Terrain-relative maps and maps whose underground is far below zero use the lowest floor above ground.
    /// Interchange's garage band contains typical outdoor height, so the surface matches the garage.
    /// Indoor maps whose lower floor is a basement use the floor that contains standing height 0.5 m.
    /// </summary>
    public static LocalMapLayer? GroundEquivalent(LocalMap map)
    {
        var floors = map.Layers.Where(l => !l.IsSurface).ToList();
        if (floors.Count == 0) return null;
        if (floors.Any(l => l.Mode == LocalLayerMode.TerrainRelative))
            return floors.Where(l => !l.IsUnderground).OrderBy(l => l.PlayerYMin).FirstOrDefault() ?? floors[0];

        var underground = floors.Where(l => l.IsUnderground).OrderBy(l => l.PlayerYMin).FirstOrDefault();
        if (underground != null)
        {
            if (underground.PlayerYMin <= 0.5 && underground.PlayerYMax > 0.5) return underground;
            return floors.Where(l => !l.IsUnderground).OrderBy(l => l.PlayerYMin).FirstOrDefault() ?? underground;
        }

        var atHalf = floors.Where(l => l.PlayerYMin <= 0.5 && l.PlayerYMax > 0.5).OrderBy(l => l.PlayerYMin).FirstOrDefault();
        return atHalf ?? floors.OrderBy(l => l.PlayerYMin).First();
    }

    public static LocalMapLayer? MarkerFloor(LocalMap map, Vec3 p)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)) return null;
        return map.Select(p);
    }

    public static FloorSide Compare(LocalMap? map, string? shownId, Vec3 p)
    {
        if (map == null || string.IsNullOrEmpty(shownId)) return FloorSide.Unknown;
        if (map.NeedsTerrain && map.Terrain == null) return FloorSide.Unknown;
        var shown = map.Layer(shownId);
        if (shown == null) return FloorSide.Unknown;
        if (!double.IsFinite(p.Y)) return FloorSide.Unknown;
        var marker = MarkerFloor(map, p);
        if (marker == null) return FloorSide.Unknown;
        if (marker.Id == shown.Id) return FloorSide.Same;
        // Surface and its ground-level floor are the same level.
        double a = Rank(map, shown);
        double b = Rank(map, marker);
        if (shown.IsSurface && marker.Id == GroundEquivalent(map)?.Id) return FloorSide.Same;
        if (marker.IsSurface && shown.Id == GroundEquivalent(map)?.Id) return FloorSide.Same;
        if (Math.Abs(a - b) < 0.01) return FloorSide.Same;
        return b < a ? FloorSide.Below : FloorSide.Above;
    }

    /// <summary>True when a store/location label should be drawn on the shown floor.</summary>
    public static bool LabelVisible(LocalMap? map, string? shownId, MapLabel label)
    {
        if (map == null || string.IsNullOrEmpty(shownId)) return true;
        // tarkov.dev treats a missing bound as open: bottom -1000, top 1000.
        // Reserve labels only have bottom -6, so they cover everything from just above the bunkers upward.
        if (label.Bottom is null && label.Top is null) return true;
        double bottom = label.Bottom ?? -1000;
        double top = label.Top ?? 1000;
        if (!double.IsFinite(bottom) || !double.IsFinite(top) || top < bottom) return true;
        var shown = map.Layer(shownId);
        if (shown == null) return true;

        // Reserve gives only bottom -6 and no top. That is an above-ground cutoff, not a local floor.
        // Show those names on the surface and every floor above ground, and hide them underground.
        if (label.Bottom is not null && label.Top is null)
            return !shown.IsUnderground;

        var floors = map.Layers.Where(l => !l.IsSurface).ToList();
        if (floors.Count == 0) return true;

        bool terrainRelative = floors.Any(l => l.Mode == LocalLayerMode.TerrainRelative);
        double? terrain = null;
        if (terrainRelative)
        {
            if (map.Terrain == null) return true;
            terrain = map.Terrain.HeightAt(label.X, label.Z);
            if (terrain is not { } t || !double.IsFinite(t)) return true;
        }

        var owners = new List<LocalMapLayer>();
        foreach (var l in floors)
        {
            double lo = l.ClipYMin ?? l.PlayerYMin;
            double hi = l.ClipYMax ?? l.PlayerYMax;
            if (l.Mode == LocalLayerMode.TerrainRelative && terrain is { } th)
            {
                lo += th;
                hi += th;
            }
            if (bottom <= hi && top >= lo) owners.Add(l);
        }
        // A narrow label range can graze the next floor's slice. Keep the floor it overlaps most,
        // plus any other floor that covers most of the label. Wide ranges still belong to every floor they span.
        if (owners.Count > 1 && top - bottom <= 4)
        {
            double best = -1;
            var scored = new List<(LocalMapLayer Layer, double Overlap)>();
            foreach (var l in owners)
            {
                double lo = l.ClipYMin ?? l.PlayerYMin;
                double hi = l.ClipYMax ?? l.PlayerYMax;
                if (l.Mode == LocalLayerMode.TerrainRelative && terrain is { } th)
                {
                    lo += th;
                    hi += th;
                }
                double overlap = Math.Min(top, hi) - Math.Max(bottom, lo);
                scored.Add((l, overlap));
                if (overlap > best) best = overlap;
            }
            owners = scored.Where(s => s.Overlap >= best - 0.05 || s.Overlap >= (top - bottom) * 0.6).Select(s => s.Layer).ToList();
        }

        if (owners.Count == 0)
        {
            // A label can sit in the gap between two rendered slices. Use the nearest slice
            // when it is within 3 m; otherwise the name is outdoors.
            double mid = (bottom + top) / 2;
            LocalMapLayer? nearest = null;
            double nearestDist = double.PositiveInfinity;
            foreach (var l in floors)
            {
                double lo = l.ClipYMin ?? l.PlayerYMin;
                double hi = l.ClipYMax ?? l.PlayerYMax;
                if (l.Mode == LocalLayerMode.TerrainRelative && terrain is { } th)
                {
                    lo += th;
                    hi += th;
                }
                double dist = mid < lo ? lo - mid : mid > hi ? mid - hi : 0;
                if (dist < nearestDist)
                {
                    nearestDist = dist;
                    nearest = l;
                }
            }
            if (nearest != null && nearestDist <= 3)
                owners.Add(nearest);
        }

        if (owners.Count == 0)
        {
            // No interior slice contains this label: it is an outdoor / surface name.
            if (shown.IsSurface) return true;
            var ground = GroundEquivalent(map);
            return ground != null && shown.Id == ground.Id && ground.IsUnderground;
        }

        if (owners.Any(l => l.Id == shown.Id)) return true;
        if (shown.IsSurface)
        {
            var ground = GroundEquivalent(map);
            return ground != null && owners.Any(l => l.Id == ground.Id);
        }
        return false;
    }
}
