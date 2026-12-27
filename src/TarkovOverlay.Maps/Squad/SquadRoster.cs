// Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Logs;

namespace TarkovOverlay.Maps.Squad;

/// <summary>A squadmate to draw: world position (same space as our own screenshot fix), heading, and when it was taken (local clock).</summary>
public sealed record SquadMarker(string Id, string Name, string Map, Vec3 Position, double Yaw, DateTimeOffset SeenAtLocal)
{
    public TimeSpan Age(DateTimeOffset now) => now - SeenAtLocal < TimeSpan.Zero ? TimeSpan.Zero : now - SeenAtLocal;
    /// <summary>Last known position shown while the squad connection is reconnecting.</summary>
    public bool Reconnecting { get; init; }
    public bool IsStale(DateTimeOffset now) => Reconnecting || Age(now) > SquadRoster.StaleAfter;
    /// <summary>False when the host sent no height (Position.Y is NaN).</summary>
    public bool HasHeight => double.IsFinite(Position.Y);
}

/// <summary>
/// 1.8.0: turns the host's roster into markers for the map that is shown. Age uses the host's own clock
/// (sentAt − receivedAt) plus time since the snapshot arrived, so a wrong PC clock does not age markers.
/// </summary>
public static class SquadRoster
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan HideAfter = TimeSpan.FromMinutes(45);

    /// <summary>The map key for a scene bundle (or null when unknown).</summary>
    public static string? MapOf(string scene) => MapIds.FromScene(scene, null);

    /// <summary>Normalizes "pvp"/"regular" etc. so modes compare (PvP seasons stay separate).</summary>
    public static string NormalizeMode(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "pvp" or "regular" => "regular",
        var m => m,
    };

    /// <param name="selfId">Our member id from "welcome" (never drawn as a squadmate).</param>
    /// <param name="isShownMap">True for a map key that the shown drawing covers (its key or one of its alt maps).</param>
    /// <param name="mode">Our current game mode; null = don't filter by mode.</param>
    /// <param name="receivedAtLocal">Local time when the snapshot arrived.</param>
    public static IReadOnlyList<SquadMarker> Markers(SquadSnapshot? snap, string? selfId, Func<string, bool> isShownMap, string? mode,
        DateTimeOffset receivedAtLocal)
    {
        if (snap == null) return Array.Empty<SquadMarker>();
        var list = new List<SquadMarker>();
        foreach (var m in snap.Members)
        {
            if (m.Position is not { } p || m.ReceivedAt is not { } rx) continue;
            if (!string.IsNullOrEmpty(selfId) && m.Id == selfId) continue;
            if (MapOf(p.Scene) is not { } map || !isShownMap(map)) continue;
            if (mode != null && p.Mode.Length > 0 && NormalizeMode(p.Mode) != NormalizeMode(mode)) continue;
            var ageAtArrival = snap.SentAt - rx;
            if (ageAtArrival < TimeSpan.Zero) ageAtArrival = TimeSpan.Zero;
            if (ageAtArrival > HideAfter) continue;
            list.Add(new SquadMarker(m.Id, m.Name, map, new Vec3(p.X, p.Y, p.Z), p.Yaw, receivedAtLocal - ageAtArrival));
        }
        return list;
    }
}
