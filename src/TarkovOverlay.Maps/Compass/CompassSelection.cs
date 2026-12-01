using TarkovOverlay.Maps.Extracts;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Quests;

namespace TarkovOverlay.Maps.Compass;

public enum CompassTargetKind { Extract, Quest }

/// <summary>A thing the FPS compass can point at: a nearby extract or a quest objective, with world yaw and range.</summary>
public sealed record CompassTarget(CompassTargetKind Kind, string Id, string Label, Vec3 Position, double DistanceMeters, double WorldYaw);

/// <summary>One quest objective spot that could become the compass's primary / fallback target.</summary>
public sealed record CompassQuestSpot(
    string TaskId, string ObjectiveId, string TaskName, string Objective, Vec3 Position,
    QuestAvailability Availability, bool Pinned);

/// <summary>Picks the nearest available extract and the primary (or nearest active) quest objective for the compass.</summary>
public static class CompassSelection
{
    /// <summary>
    /// Closest extract the player can use. When a double-O exit list is present, only those ids are considered.
    /// Transits are ignored unless no regular extract remains. Returns null when the list is empty.
    /// </summary>
    public static CompassTarget? NearestExtract(IEnumerable<ExtractMarker> extracts, Vec3 player, IReadOnlySet<string>? listedIds)
    {
        var list = extracts.ToList();
        if (listedIds != null) list = list.Where(e => listedIds.Contains(e.Id)).ToList();
        var pool = list.Any(e => e.Kind != ExtractKind.Transit)
            ? list.Where(e => e.Kind != ExtractKind.Transit)
            : list.AsEnumerable();
        return Nearest(pool.Select(e => (e.Id, e.Name, e.Position, CompassTargetKind.Extract)), player);
    }

    /// <summary>
    /// The manually starred objective if it still has a spot on this map; otherwise the nearest active-and-selected
    /// (pinned) objective, then any active one, then any pinned one.
    /// </summary>
    public static CompassTarget? QuestObjective(
        IEnumerable<CompassQuestSpot> spots, Vec3 player, string? primaryTaskId, string? primaryObjectiveId)
    {
        var list = spots.ToList();
        if (primaryTaskId != null)
        {
            var primary = list.Where(s => s.TaskId == primaryTaskId
                && (primaryObjectiveId == null || s.ObjectiveId == primaryObjectiveId)).ToList();
            var hit = NearestSpot(primary, player);
            if (hit != null) return hit;
        }
        var fallback = list.Where(s => s.Availability == QuestAvailability.Active && s.Pinned).ToList();
        if (fallback.Count == 0) fallback = list.Where(s => s.Availability == QuestAvailability.Active).ToList();
        if (fallback.Count == 0) fallback = list.Where(s => s.Pinned).ToList();
        return NearestSpot(fallback, player);
    }

    private static CompassTarget? NearestSpot(IEnumerable<CompassQuestSpot> spots, Vec3 player) =>
        Nearest(spots.Select(s => (s.TaskId + ":" + s.ObjectiveId, ShortLabel(s), s.Position, CompassTargetKind.Quest)), player);

    private static string ShortLabel(CompassQuestSpot s)
    {
        var t = s.TaskName.Trim();
        var o = s.Objective.Trim();
        if (o.Length == 0) return t;
        if (t.Length == 0) return o;
        // Keep it short for the tape: quest name, plus a hint when the objective isn't just the quest name.
        if (o.StartsWith(t, StringComparison.OrdinalIgnoreCase)) return o.Length <= 28 ? o : o[..27] + "…";
        return t.Length <= 28 ? t : t[..27] + "…";
    }

    private static CompassTarget? Nearest(IEnumerable<(string Id, string Label, Vec3 Position, CompassTargetKind Kind)> items, Vec3 player)
    {
        CompassTarget? best = null;
        double bestD = double.PositiveInfinity;
        foreach (var it in items)
        {
            var d = CompassMath.HorizontalDistance(player, it.Position);
            if (d < bestD)
            {
                bestD = d;
                best = new CompassTarget(it.Kind, it.Id, it.Label, it.Position, d, CompassMath.WorldYaw(player, it.Position));
            }
        }
        return best;
    }
}
