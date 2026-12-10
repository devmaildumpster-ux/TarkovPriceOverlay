using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Compass;

/// <summary>
/// Compass math. Yaw is Unity world yaw: 0 faces +Z, 90 faces +X (what <see cref="Rotation.YawFromQuaternion"/> and
/// screenshot filenames use). 1.8.0: the tape's N/E/S/W follow the map's north (up on the tarkov.dev drawing),
/// not world +Z: most drawings are rotated (coordinateRotation 180° on Customs, Woods, Shoreline…, 90° on Factory,
/// 270° on Labs / Labyrinth), so world +Z pointed down or sideways there and the compass read S while the map
/// arrow pointed N. Use <see cref="MapNorthYaw"/> and <see cref="MapHeading"/> for anything shown as a direction.
/// Relative bearings (target vs. facing) are rotation-free and unchanged.
/// </summary>
public static class CompassMath
{
    /// <summary>How many degrees of the horizon the tape shows at once (center ± 60°).</summary>
    public const double DefaultVisibleFov = 120;

    /// <summary>
    /// The world yaw that points straight up ("north") on a map drawing, from its projection. Exact for any rotation and
    /// for non-square scales (e.g. Icebreaker): projects one screen pixel "up" back into the world.
    /// </summary>
    public static double MapNorthYaw(MapTransform t)
    {
        var p0 = t.ToMap(0, 0);
        var a = t.ToGame(p0);
        var b = t.ToGame(new MapPoint(p0.X, p0.Y - 1));
        return WorldYaw(a.X, a.Z, b.X, b.Z);
    }

    /// <summary>A world yaw as a compass heading relative to the map's north (0 = up on the map, 90 = right).</summary>
    public static double MapHeading(double worldYaw, double mapNorthYaw) => MapTransform.Normalize(worldYaw - mapNorthYaw);

    /// <summary>World yaw from one ground point toward another: atan2(Δx, Δz), normalized to [0, 360).</summary>
    public static double WorldYaw(double fromX, double fromZ, double toX, double toZ)
    {
        double dx = toX - fromX, dz = toZ - fromZ;
        if (dx * dx + dz * dz < 1e-18) return 0;
        return MapTransform.Normalize(Math.Atan2(dx, dz) * 180.0 / Math.PI);
    }

    public static double WorldYaw(Vec3 from, Vec3 to) => WorldYaw(from.X, from.Z, to.X, to.Z);

    /// <summary>
    /// Signed relative bearing in (−180, 180]: 0 = the target is dead ahead, +90 = 90° to the right, −90 = to the
    /// left, 180 = directly behind.
    /// </summary>
    public static double RelativeBearing(double playerYaw, double targetYaw)
    {
        var d = MapTransform.Normalize(targetYaw - playerYaw);
        if (d > 180) d -= 360;
        if (d <= -180) d += 360;
        if (Math.Abs(d + 180) < 1e-9) d = 180;
        return d;
    }

    /// <summary>Horizontal (ground-plane) distance in metres. Tarkov's world units are metres.</summary>
    public static double HorizontalDistance(double x1, double z1, double x2, double z2)
    {
        double dx = x2 - x1, dz = z2 - z1;
        return Math.Sqrt(dx * dx + dz * dz);
    }

    public static double HorizontalDistance(Vec3 a, Vec3 b) => HorizontalDistance(a.X, a.Z, b.X, b.Z);

    /// <summary>Horizontal FOV from a vertical FOV and the window's width/height aspect (all degrees except aspect).</summary>
    public static double HorizontalFov(double verticalFovDegrees, double aspectWidthOverHeight)
    {
        if (verticalFovDegrees <= 0 || aspectWidthOverHeight <= 0) return 0;
        var v = verticalFovDegrees * Math.PI / 180.0;
        return 2 * Math.Atan(Math.Tan(v / 2) * aspectWidthOverHeight) * 180.0 / Math.PI;
    }

    /// <summary>
    /// Degrees of yaw change from a horizontal pixel shift of the world on screen.
    /// When the player turns right (yaw increases) the world shifts left (dx &lt; 0), so dYaw = −dx × (hFov / width).
    /// </summary>
    public static double YawDeltaFromShift(double dxPixels, double imageWidth, double horizontalFovDegrees)
    {
        if (imageWidth <= 0) return 0;
        return -dxPixels * (horizontalFovDegrees / imageWidth);
    }

    /// <summary>Clamp a relative bearing onto the visible tape. Off-tape bearings sit on the left (−1) or right (+1) edge.</summary>
    public static (double Placed, bool OffTape, int Edge) PlaceOnTape(double relativeBearing, double visibleFov = DefaultVisibleFov)
    {
        double half = visibleFov / 2;
        if (relativeBearing > half) return (half, true, 1);
        if (relativeBearing < -half) return (-half, true, -1);
        return (relativeBearing, false, 0);
    }

    /// <summary>0 = left edge of the tape, 0.5 = center (ahead), 1 = right edge.</summary>
    public static double TapeFraction(double placedBearing, double visibleFov = DefaultVisibleFov) =>
        visibleFov <= 0 ? 0.5 : 0.5 + placedBearing / visibleFov;

    public static readonly (string Label, double Yaw)[] Cardinals =
    {
        ("N", 0), ("NE", 45), ("E", 90), ("SE", 135), ("S", 180), ("SW", 225), ("W", 270), ("NW", 315),
    };

    public static string FormatDistance(double meters) =>
        meters < 10 ? $"{meters:0.0}m" : $"{Math.Round(meters):0}m";

    public static string FormatHeading(double yaw) => $"{MapTransform.Normalize(yaw):0}°";
}
