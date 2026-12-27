using TarkovOverlay.Maps.Extracts;

namespace TarkovOverlay.Maps.Logs;

public enum RaidPhase { Menu, Loading, Matching, Countdown, InRaid }

public sealed record RaidSnapshot(RaidPhase Phase, string? MapNormalizedName, string? SessionMode, PlayerSide? DetectedSide,
    string? ShortId, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, string? UnknownLocation = null);

/// <summary>
/// Raid state machine over <see cref="LogEvent"/>s: which map is loading/loaded, when the raid starts and ends,
/// and a PMC/Scav guess. PMC raids log "GameStarting" (countdown) a few seconds before "GameStarted"; Scav raids
/// start without the countdown (same heuristic TarkovMonitor uses).
/// </summary>
public sealed class RaidTracker
{
    private DateTimeOffset? _startingAt;
    public RaidPhase Phase { get; private set; } = RaidPhase.Menu;
    public string? Map { get; private set; }
    /// <summary>The location or scene from the log when it could not be recognized; the previous map is cleared.</summary>
    public string? UnknownLocation { get; private set; }
    private LogEvent? _unknownEvent;
    /// <summary>1.8.0: the raw lower-case scene bundle from the log ("maps/customs_preset.bundle"); squad sharing sends it.</summary>
    public string? Scene { get; private set; }
    public string? SessionMode { get; private set; }
    public PlayerSide? Side { get; private set; }
    /// <summary>Side inferred from EXIT01 vs EXFIL01 labels on the in-raid exit list (1.4.1). Cleared when the raid ends.</summary>
    public PlayerSide? ListSide { get; private set; }
    public string? ShortId { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>
    /// The side to filter exits by when the user left the side on Auto: null (= show every exit) in menus — the last
    /// raid's side is stale there. In PvE the GameStarting countdown is not trusted (local PvE often logs a countdown
    /// for both sides), so Auto stays on every exit until the exit list is read: EXIT01… means Scav, EXFIL01… means PMC.
    /// </summary>
    public PlayerSide? ExtractSide => Phase == RaidPhase.Menu ? null : (ListSide ?? (IsPve(SessionMode) ? null : Side));

    /// <summary>Records a side read from EXIT/EXFIL row labels. Ignored once the raid has already ended.</summary>
    public void SetListSide(PlayerSide? side)
    {
        if (Phase == RaidPhase.Menu) return;
        ListSide = side;
    }

    public static bool IsPve(string? sessionMode) => sessionMode != null && sessionMode.Contains("pve", StringComparison.OrdinalIgnoreCase);

    public RaidSnapshot Snapshot => new(Phase, Map, SessionMode, Side, ShortId, StartedAt, EndedAt, UnknownLocation);

    /// <summary>Retries an unrecognized location after the map feed has loaded. Returns true when it is now recognized.</summary>
    public bool RetryUnknownLocation()
    {
        if (_unknownEvent is not { } e) return false;
        var map = e.Kind == LogEventKind.MapLoading ? MapIds.FromScene(e.Value, e.Extra) : MapIds.FromLocation(e.Value);
        if (map == null) return false;
        Map = map;
        UnknownLocation = null;
        _unknownEvent = null;
        return true;
    }

    private void SetLocation(LogEvent e, string? map)
    {
        Map = map;
        if (map != null) { UnknownLocation = null; _unknownEvent = null; return; }
        var raw = !string.IsNullOrWhiteSpace(e.Value) ? e.Value : e.Kind == LogEventKind.MapLoading ? e.Extra : null;
        UnknownLocation = string.IsNullOrWhiteSpace(raw) ? "unknown" : raw.Trim();
        _unknownEvent = e;
    }

    /// <summary>Applies one event. Returns true when the snapshot changed.</summary>
    public bool Apply(LogEvent e)
    {
        var before = Snapshot;
        switch (e.Kind)
        {
            case LogEventKind.SessionMode:
                SessionMode = e.Value;
                break;
            case LogEventKind.MapLoading:
                Phase = RaidPhase.Loading;
                SetLocation(e, MapIds.FromScene(e.Value, e.Extra));
                Scene = string.IsNullOrWhiteSpace(e.Value) ? null : e.Value.Trim().ToLowerInvariant();
                Side = null; ListSide = null; ShortId = null; StartedAt = null; EndedAt = null; _startingAt = null;
                break;
            case LogEventKind.MapLoaded:
                SetLocation(e, MapIds.FromLocation(e.Value));
                ShortId = e.Extra;
                if (Phase is RaidPhase.Menu or RaidPhase.Loading) Phase = RaidPhase.Matching;
                break;
            case LogEventKind.RaidStarting:
                _startingAt = e.Time;
                Phase = RaidPhase.Countdown;
                break;
            case LogEventKind.RaidStarted:
                StartedAt = e.Time;
                Side = _startingAt is { } s && e.Time is { } t && (t - s).TotalSeconds > 3 ? PlayerSide.Pmc : PlayerSide.Scav;
                Phase = RaidPhase.InRaid;
                break;
            case LogEventKind.MatchingAborted:
                Phase = RaidPhase.Menu;
                break;
            case LogEventKind.RaidExited:
                if (Phase != RaidPhase.Menu) { EndedAt = e.Time; Phase = RaidPhase.Menu; }
                break;
            case LogEventKind.ProfileSelected:
                if (Phase == RaidPhase.InRaid) EndedAt = e.Time;
                if (Phase is RaidPhase.InRaid or RaidPhase.Countdown) Phase = RaidPhase.Menu;
                break;
        }
        return Snapshot != before;
    }
}

/// <summary>EFT location ids / scene bundles → tarkov.dev normalizedName (fallback when the map feed isn't loaded yet).</summary>
public static class MapIds
{
    private static readonly Dictionary<string, string> Locations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["factory4_day"] = "factory", ["factory4"] = "factory", ["factory4_night"] = "night-factory",
        ["bigmap"] = "customs", ["Woods"] = "woods", ["Lighthouse"] = "lighthouse", ["Shoreline"] = "shoreline",
        ["RezervBase"] = "reserve", ["Rezerv_Base"] = "reserve", ["Interchange"] = "interchange", ["Shopping_Mall"] = "interchange",
        ["TarkovStreets"] = "streets-of-tarkov", ["city"] = "streets-of-tarkov", ["laboratory"] = "the-lab",
        ["Sandbox"] = "ground-zero", ["Sandbox_high"] = "ground-zero-21", ["Sandbox_start"] = "ground-zero-tutorial",
        ["End_of_line"] = "end-of-the-line",
        ["Terminal"] = "terminal", ["Labyrinth"] = "the-labyrinth", ["Icebreaker"] = "icebreaker",
        ["laboratory_dark"] = "the-lab-dark", ["laboratory_event"] = "infected-lab", ["factory_event"] = "infected-factory",
        ["factory_day"] = "factory", ["factory_night"] = "night-factory",
    };

    private static readonly Dictionary<string, string> Scenes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["maps/factory_day_preset.bundle"] = "factory", ["maps/factory_preset.bundle"] = "factory",
        ["maps/factory_night_preset.bundle"] = "night-factory", ["maps/customs_preset.bundle"] = "customs",
        ["maps/woods_preset.bundle"] = "woods", ["maps/lighthouse_preset.bundle"] = "lighthouse",
        ["maps/shoreline_preset.bundle"] = "shoreline", ["maps/rezerv_base_preset.bundle"] = "reserve",
        ["maps/shopping_mall.bundle"] = "interchange", ["maps/city_preset.bundle"] = "streets-of-tarkov",
        ["maps/laboratory_preset.bundle"] = "the-lab", ["maps/sandbox_preset.bundle"] = "ground-zero",
        ["maps/sandbox_high_preset.bundle"] = "ground-zero-21", ["maps/sandbox_start_preset.bundle"] = "ground-zero-tutorial",
        ["maps/end_of_line_preset.bundle"] = "end-of-the-line",
        ["maps/terminal_preset.bundle"] = "terminal", ["maps/labyrinth_preset.bundle"] = "the-labyrinth",
        ["maps/icebreaker.bundle"] = "icebreaker", ["maps/laboratory_dark_preset.bundle"] = "the-lab-dark",
        ["maps/laboratory_event_preset.bundle"] = "infected-lab", ["maps/factory_event_preset.bundle"] = "infected-factory",
    };

    /// <summary>Optional live lookups from the map feed (scenePath / nameId), consulted first.</summary>
    public static Func<string, string?>? FeedByScene { get; set; }
    public static Func<string, string?>? FeedByLocation { get; set; }

    public static string? FromLocation(string? nameId)
    {
        if (string.IsNullOrWhiteSpace(nameId)) return null;
        return FeedByLocation?.Invoke(nameId) ?? (Locations.TryGetValue(nameId, out var n) ? n : null);
    }

    /// <summary>1.8.0: a scene bundle for a normalized map name (reverse of <see cref="FromScene"/>), for squad sharing when the log's scene is unknown.</summary>
    public static string? SceneFor(string? normalizedName)
    {
        if (string.IsNullOrWhiteSpace(normalizedName)) return null;
        foreach (var kv in Scenes)
            if (kv.Key.StartsWith("maps/", StringComparison.OrdinalIgnoreCase) && string.Equals(kv.Value, normalizedName, StringComparison.OrdinalIgnoreCase)) return kv.Key.ToLowerInvariant();
        return null;
    }

    public static string? FromScene(string? scenePath, string? rcid)
    {
        if (!string.IsNullOrWhiteSpace(scenePath))
        {
            var f = FeedByScene?.Invoke(scenePath);
            if (f != null) return f;
            if (Scenes.TryGetValue(scenePath, out var n)) return n;
        }
        return FromLocation(rcid);
    }
}
