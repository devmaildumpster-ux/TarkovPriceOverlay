using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Squad;

namespace TarkovOverlay.Maps.Compass;

/// <summary>Where a squadmate is vertically compared with us.</summary>
public enum SquadLevel { Unknown, Same, Above, Below }

/// <summary>A squadmate pip on the FPS compass: world yaw from us to them, range, floor hint and freshness.</summary>
public sealed record CompassSquadPip(string Id, string Name, double WorldYaw, double DistanceMeters, SquadLevel Level, double HeightDelta, bool Stale);

/// <summary>
/// 1.8.0: squadmates on the compass rose. Bearing is from our last screenshot position to theirs; when their height
/// (screenshot y) differs from ours by more than <see cref="FloorThresholdMeters"/> the tape shows ▲ (higher) or ▼ (lower).
/// </summary>
public static class CompassSquad
{
    /// <summary>More than this many metres of height difference counts as "another floor".</summary>
    public const double FloorThresholdMeters = 3.0;
    /// <summary>Pips older than this are not shown on the compass (the map still shows them, faded).</summary>
    public static readonly TimeSpan HideAfter = TimeSpan.FromMinutes(10);

    public static SquadLevel Level(double myY, double theirY)
    {
        if (!double.IsFinite(myY) || !double.IsFinite(theirY)) return SquadLevel.Unknown;
        double d = theirY - myY;
        return d > FloorThresholdMeters ? SquadLevel.Above : d < -FloorThresholdMeters ? SquadLevel.Below : SquadLevel.Same;
    }

    /// <summary>Pips for squadmates already filtered to our map; nearest first. Too-old ones are dropped, older-than-2-min ones flagged stale.</summary>
    public static IReadOnlyList<CompassSquadPip> Pips(Vec3 me, IEnumerable<SquadMarker> squad, DateTimeOffset now)
    {
        var list = new List<CompassSquadPip>();
        foreach (var m in squad)
        {
            var age = m.Age(now);
            if (age > HideAfter) continue;
            double dist = CompassMath.HorizontalDistance(me, m.Position);
            var level = Level(me.Y, m.Position.Y);
            list.Add(new CompassSquadPip(m.Id, m.Name, CompassMath.WorldYaw(me, m.Position), dist, level,
                level == SquadLevel.Unknown ? double.NaN : m.Position.Y - me.Y, m.IsStale(now)));
        }
        return list.OrderBy(p => p.DistanceMeters).ToList();
    }
}
