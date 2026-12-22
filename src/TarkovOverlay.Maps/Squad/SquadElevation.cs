using System.Globalization;
using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Squad;

/// <summary>
/// Squadmate elevation and distance on the 2D map, relative to our last screenshot position. Uses the compass's
/// 3 m floor threshold so the map and the compass agree on "another floor".
/// </summary>
public static class SquadElevation
{
    public sealed record Info(double DistanceMeters, SquadLevel Level, double? HeightDelta)
    {
        public bool DifferentFloor => Level is SquadLevel.Above or SquadLevel.Below;
    }

    /// <summary>Null when there is no own position. Height delta is null when either height is missing.</summary>
    public static Info? Compute(Vec3? me, Vec3 them, bool themHasHeight)
    {
        if (me is not { } m) return null;
        double dx = them.X - m.X, dz = them.Z - m.Z;
        double dist = Math.Sqrt(dx * dx + dz * dz);
        if (!double.IsFinite(dist)) return null;
        if (!themHasHeight || !double.IsFinite(them.Y) || !double.IsFinite(m.Y))
            return new Info(dist, SquadLevel.Unknown, null);
        return new Info(dist, CompassSquad.Level(m.Y, them.Y), them.Y - m.Y);
    }

    private static string Meters(double v) => v.ToString("0", CultureInfo.InvariantCulture);

    /// <summary>Compact label cue: "▲ +4m" / "▼ -5m"; empty on the same floor or when unknown.</summary>
    public static string LabelCue(Info? i)
    {
        if (i is not { HeightDelta: { } d } || !i.DifferentFloor) return "";
        return i.Level == SquadLevel.Above ? $"▲ +{Meters(Math.Abs(d))}m" : $"▼ -{Meters(Math.Abs(d))}m";
    }

    /// <summary>Tooltip line: "42 m away · Above you (+4.2 m)" / "Same floor" / "Height unknown". Empty without own position.</summary>
    public static string TooltipLine(Info? i)
    {
        if (i == null) return "";
        string dist = $"{Meters(i.DistanceMeters)} m away";
        if (i.HeightDelta is not { } d) return dist + " · height unknown";
        string dd = Math.Abs(d).ToString("0.#", CultureInfo.InvariantCulture);
        return i.Level switch
        {
            SquadLevel.Above => $"{dist} · Above you (+{dd} m)",
            SquadLevel.Below => $"{dist} · Below you (-{dd} m)",
            _ => $"{dist} · Same floor ({d.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)} m)",
        };
    }
}
