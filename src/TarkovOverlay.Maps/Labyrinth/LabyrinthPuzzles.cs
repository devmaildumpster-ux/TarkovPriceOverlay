using System.Text.Json;
using System.Text.RegularExpressions;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Labyrinth;

public enum LabyrinthMarkerKind
{
    KeySpawn,
    ToolSpawn,
    LockedDoor,
    BurnDoor,
    Switch,
    Hazard,
}

public sealed record LabyrinthStep(
    int Number,
    string Id,
    string Text,
    IReadOnlyList<string> MarkerTags,
    bool HasPlaceholderMarker = false);

public sealed record LabyrinthRoomDef(
    int Chamber,
    string Id,
    string Name,
    string ZoneId,
    Vec3 Spawn,
    IReadOnlyList<LabyrinthStep> Steps)
{
    public string DisplayTitle => $"Escape: Chamber {Chamber} – {Name}";
    public string ShortTitle => $"Ch {Chamber} – {Name}";
}

public sealed record LabyrinthMarker(
    string Id,
    int Chamber,
    LabyrinthMarkerKind Kind,
    Vec3 Position,
    string Label,
    string Detail,
    int? StepNumber,
    string? FloorTag,
    string? ItemId,
    IReadOnlyList<Vec3>? Outline = null);

public sealed record LabyrinthPlaceholder(
    int Chamber,
    string Id,
    string Label,
    int? StepNumber,
    Vec3? Position,
    bool IsPlaceholder,
    string? Note);

/// <summary>
/// 1.9.1: Labyrinth start-room puzzle catalog and runtime marker resolver.
/// Loads authored room steps and explicit marker assignment rules (including Chamber 5's gas torch spots,
/// which nearest-spawn grouping would misassign to Chamber 4) and binds them to live tarkov.dev MapInfo markers.
/// </summary>
public sealed class LabyrinthPuzzleCatalog
{
    public const double DefaultDetectRadiusMeters = 25.0;

    public static LabyrinthPuzzleCatalog Default { get; } = LoadEmbedded();

    public string Credit { get; }
    public IReadOnlyList<LabyrinthRoomDef> Rooms { get; }
    public IReadOnlyList<LabyrinthPlaceholder> Placeholders { get; }

    private readonly IReadOnlyList<RoomEntry> _entries;

    private LabyrinthPuzzleCatalog(string credit, IReadOnlyList<RoomEntry> entries)
    {
        Credit = credit;
        _entries = entries;
        Rooms = entries.Select(e => e.Room).ToList();
        Placeholders = entries.SelectMany(e => e.Placeholders).ToList();
    }

    public static bool IsLabyrinth(string? normalizedName) =>
        string.Equals(normalizedName, "the-labyrinth", StringComparison.OrdinalIgnoreCase)
        || string.Equals(normalizedName, "labyrinth", StringComparison.OrdinalIgnoreCase);

    public LabyrinthRoomDef? ByChamber(int chamber) =>
        Rooms.FirstOrDefault(r => r.Chamber == chamber);

    /// <summary>
    /// Detects which of the 5 Labyrinth start rooms a player position belongs to by picking the nearest start spawn
    /// within <paramref name="maxDistanceMeters"/>. Returns null when the position is farther than the threshold.
    /// </summary>
    public LabyrinthRoomDef? DetectRoom(Vec3 position, double maxDistanceMeters = DefaultDetectRadiusMeters)
    {
        if (maxDistanceMeters <= 0) return null;
        double bestDistSq = maxDistanceMeters * maxDistanceMeters;
        LabyrinthRoomDef? best = null;
        foreach (var room in Rooms)
        {
            double dx = position.X - room.Spawn.X;
            double dy = position.Y - room.Spawn.Y;
            double dz = position.Z - room.Spawn.Z;
            double dSq = dx * dx + dy * dy + dz * dz;
            if (dSq <= bestDistSq)
            {
                bestDistSq = dSq;
                best = room;
            }
        }
        return best;
    }

    /// <summary>
    /// Resolves puzzle markers for all 5 start rooms from the live tarkov.dev MapInfo, falling back gracefully
    /// when switch IDs change or a pre-1.9.1 cached feed has no hazards.
    /// </summary>
    public IReadOnlyList<LabyrinthMarker> ResolveMarkers(MapInfo? mapInfo)
    {
        var result = new List<LabyrinthMarker>();
        var loose = mapInfo?.LootLoose ?? Array.Empty<LootLooseSpot>();
        var locks = mapInfo?.Locks ?? Array.Empty<LockSpot>();
        var switches = mapInfo?.Switches ?? Array.Empty<SwitchInfo>();
        var hazards = mapInfo?.Hazards ?? Array.Empty<HazardSpot>();

        foreach (var entry in _entries)
        {
            var r = entry.Room;
            var rules = entry.Rules;

            // 1. Key spawns (Key 01..04)
            if (!string.IsNullOrEmpty(rules.KeyItemId))
            {
                int idx = 0;
                foreach (var spot in loose)
                {
                    if (!spot.ItemIds.Any(id => string.Equals(id, rules.KeyItemId, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    idx++;
                    var label = rules.KeyLabel ?? "Key";
                    result.Add(new LabyrinthMarker(
                        Id: $"c{r.Chamber}-key-{idx}",
                        Chamber: r.Chamber,
                        Kind: LabyrinthMarkerKind.KeySpawn,
                        Position: spot.Position,
                        Label: label,
                        Detail: rules.KeyDetail ?? $"Possible {label} spawn in Chamber {r.Chamber}.",
                        StepNumber: rules.KeyStep,
                        FloorTag: null,
                        ItemId: rules.KeyItemId));
                }
            }

            // 2. Tool spawns (Valve handwheel in Ch2; BBQ-S43 gas torch explicitly assigned to Ch3 vs Ch5)
            if (!string.IsNullOrEmpty(rules.ToolItemId))
            {
                int idx = 0;
                foreach (var spot in loose)
                {
                    if (!spot.ItemIds.Any(id => string.Equals(id, rules.ToolItemId, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (!MatchesToolRule(spot.Position, rules))
                        continue;
                    idx++;
                    string? floorTag = rules.ToolUpstairsY is { } upY && spot.Position.Y >= upY ? "Upstairs" : null;
                    var baseLabel = rules.ToolLabel ?? "Tool";
                    var detail = rules.ToolDetail ?? (floorTag != null
                        ? $"Possible {baseLabel} spawn ({floorTag}, height {spot.Position.Y:0.#} m)."
                        : $"Possible {baseLabel} spawn in Chamber {r.Chamber}.");
                    result.Add(new LabyrinthMarker(
                        Id: $"c{r.Chamber}-tool-{idx}",
                        Chamber: r.Chamber,
                        Kind: LabyrinthMarkerKind.ToolSpawn,
                        Position: spot.Position,
                        Label: floorTag != null ? $"{baseLabel} ↑" : baseLabel,
                        Detail: detail,
                        StepNumber: rules.ToolStep,
                        FloorTag: floorTag,
                        ItemId: rules.ToolItemId));
                }
            }

            // 3. Locked door
            if (!string.IsNullOrEmpty(rules.LockKeyId))
            {
                int idx = 0;
                foreach (var lk in locks)
                {
                    if (!string.Equals(lk.KeyId, rules.LockKeyId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    idx++;
                    var label = rules.LockLabel ?? "Locked door";
                    result.Add(new LabyrinthMarker(
                        Id: $"c{r.Chamber}-lock-{idx}",
                        Chamber: r.Chamber,
                        Kind: LabyrinthMarkerKind.LockedDoor,
                        Position: lk.Position,
                        Label: label,
                        Detail: rules.LockDetail ?? $"Unlock this door with the marked key in Chamber {r.Chamber}.",
                        StepNumber: rules.LockStep,
                        FloorTag: null,
                        ItemId: rules.LockKeyId));
                }
            }

            // 4. Switches (buttons, valve pipe, trap levers, burn doors)
            int swIdx = 0;
            foreach (var swRule in rules.Switches)
            {
                swIdx++;
                var matched = MatchSwitch(switches, swRule);
                var pos = matched?.Position ?? swRule.FallbackPosition;
                if (pos == null) continue;
                result.Add(new LabyrinthMarker(
                    Id: $"c{r.Chamber}-sw-{swIdx}",
                    Chamber: r.Chamber,
                    Kind: swRule.Kind,
                    Position: pos.Value,
                    Label: swRule.Label,
                    Detail: swRule.Detail,
                    StepNumber: swRule.Step,
                    FloorTag: null,
                    ItemId: null));
            }

            // 5. Authored placeholders that have coordinates filled in (e.g. Ch4 crawl hole once set)
            foreach (var ph in entry.Placeholders)
            {
                if (ph.Position is not { } pos) continue;
                result.Add(new LabyrinthMarker(
                    Id: ph.Id,
                    Chamber: r.Chamber,
                    Kind: LabyrinthMarkerKind.Switch,
                    Position: pos,
                    Label: ph.Label,
                    Detail: ph.IsPlaceholder ? ph.Label : ph.Note ?? ph.Label,
                    StepNumber: ph.StepNumber,
                    FloorTag: null,
                    ItemId: null));
            }

            // 6. Hazards (live feed hazards near authored anchors, or authored fallback hazards when feed lacks them)
            if (rules.FallbackHazards.Count > 0)
            {
                var roomHazards = MatchHazards(hazards, rules.FallbackHazards);
                int hIdx = 0;
                foreach (var hz in roomHazards)
                {
                    hIdx++;
                    result.Add(new LabyrinthMarker(
                        Id: $"c{r.Chamber}-haz-{hIdx}",
                        Chamber: r.Chamber,
                        Kind: LabyrinthMarkerKind.Hazard,
                        Position: hz.Position,
                        Label: rules.HazardLabel ?? "Hazard",
                        Detail: rules.HazardDetail ?? "Room hazard",
                        StepNumber: rules.HazardStep,
                        FloorTag: null,
                        ItemId: null,
                        Outline: hz.Outline));
                }
            }
        }

        return result
            .Where(m => IsValidPosition(m.Position))
            .Select(m => m with
            {
                Label = DisplayLabel(m),
                Detail = ContainsInternalText(m.Detail) ? DisplayLabel(m) : m.Detail,
            })
            .ToList();
    }

    private static bool ContainsInternalText(string? text) =>
        !string.IsNullOrEmpty(text) &&
        (text.Replace("_", "").Replace("-", "").Replace(" ", "").Contains("placeholder", StringComparison.OrdinalIgnoreCase));

    /// <summary>Short, user-facing marker text. Feed identifiers and placeholder notes are never drawn on the map.</summary>
    public static string DisplayLabel(LabyrinthMarker m)
    {
        var label = m.Label?.Trim() ?? "";
        bool internalId = Regex.IsMatch(label, @"^(switch_|[0-9a-fA-F]{24,}$|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-)", RegexOptions.IgnoreCase)
            || Regex.IsMatch(label, @"\b[xyz]\s*=\s*-?\d", RegexOptions.IgnoreCase);
        if (label.Length > 0 && !ContainsInternalText(label) && !internalId) return label;
        return m.Kind switch
        {
            LabyrinthMarkerKind.KeySpawn => "Key",
            LabyrinthMarkerKind.ToolSpawn => "Tool",
            LabyrinthMarkerKind.LockedDoor => "Locked door",
            LabyrinthMarkerKind.BurnDoor => "Burn door",
            LabyrinthMarkerKind.Switch => "Switch",
            LabyrinthMarkerKind.Hazard => "Hazard",
            _ => "Marker",
        };
    }

    private static bool IsValidPosition(Vec3 p) =>
        double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);

    /// <summary>Returns the markers belonging to a specific chamber.</summary>
    public IReadOnlyList<LabyrinthMarker> MarkersForRoom(IReadOnlyList<LabyrinthMarker> all, int chamber) =>
        all.Where(m => m.Chamber == chamber).ToList();

    /// <summary>World points (spawn + non-placeholder markers) used to focus/zoom the map onto a chamber.</summary>
    public IReadOnlyList<Vec3> FocusPointsForRoom(int chamber, IReadOnlyList<LabyrinthMarker> all)
    {
        var pts = new List<Vec3>();
        if (ByChamber(chamber) is { } room) pts.Add(room.Spawn);
        foreach (var m in all)
        {
            if (m.Chamber != chamber) continue;
            pts.Add(m.Position);
            if (m.Outline != null) pts.AddRange(m.Outline);
        }
        return pts;
    }

    private static bool MatchesToolRule(Vec3 pos, RoomRules rules)
    {
        if (rules.ToolExplicitSpots.Count == 0 && rules.ToolExplicitRegion == null)
            return true;
        // First: match any explicitly authored spot within 4 m
        foreach (var s in rules.ToolExplicitSpots)
            if (Dist2DSq(pos, s) <= 16.0) return true;
        // Second: match explicit bounding region (handles minor feed coordinate shifts while keeping Ch5 torches out of Ch4)
        if (rules.ToolExplicitRegion is { } box)
            return pos.X >= box.MinX && pos.X <= box.MaxX && pos.Z >= box.MinZ && pos.Z <= box.MaxZ;
        return false;
    }

    private static SwitchInfo? MatchSwitch(IReadOnlyList<SwitchInfo> switches, SwitchRule rule)
    {
        // A match without usable coordinates must not prevent the next binding method from resolving the marker.
        var available = switches.Where(s => s.Position is { } p && IsValidPosition(p)).ToList();
        if (!string.IsNullOrEmpty(rule.Id))
        {
            var byId = available.FirstOrDefault(s => string.Equals(s.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return byId;
        }

        var names = new List<string>();
        if (!string.IsNullOrEmpty(rule.NameContains)) names.Add(rule.NameContains);
        if (rule.NameAliases != null) names.AddRange(rule.NameAliases.Where(n => !string.IsNullOrEmpty(n)));
        foreach (var name in names)
        {
            var byName = available
                .Where(s => s.Name != null && s.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => rule.FallbackPosition is { } expected ? Dist3DSq(s.Position!.Value, expected) : 0)
                .FirstOrDefault();
            if (byName != null) return byName;
        }

        if (rule.FallbackPosition is { } fb)
        {
            double tolerance = rule.PositionTolerance ?? 3.0;
            return available
                .Where(s => Dist3DSq(s.Position!.Value, fb) <= tolerance * tolerance)
                .OrderBy(s => Dist3DSq(s.Position!.Value, fb))
                .FirstOrDefault();
        }
        return null;
    }

    private static double Dist3DSq(Vec3 a, Vec3 b)
    {
        double dy = a.Y - b.Y;
        return Dist2DSq(a, b) + dy * dy;
    }

    private static List<HazardSpot> MatchHazards(IReadOnlyList<HazardSpot> liveHazards, IReadOnlyList<HazardSpot> fallbacks)
    {
        if (liveHazards.Count == 0) return fallbacks.ToList();
        var matched = new List<HazardSpot>();
        foreach (var h in liveHazards)
        {
            // Exclude huge central room-wide hazard outlines (> 25 m wide)
            if (h.Outline.Count >= 3)
            {
                double spanX = h.Outline.Max(p => p.X) - h.Outline.Min(p => p.X);
                double spanZ = h.Outline.Max(p => p.Z) - h.Outline.Min(p => p.Z);
                if (spanX > 25 || spanZ > 25) continue;
            }
            if (fallbacks.Any(fb => Dist2DSq(h.Position, fb.Position) <= 36.0))
                matched.Add(h);
        }
        return matched.Count > 0 ? matched : fallbacks.ToList();
    }

    private static double Dist2DSq(Vec3 a, Vec3 b)
    {
        double dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    public static LabyrinthPuzzleCatalog LoadEmbedded()
    {
        using var s = typeof(LabyrinthPuzzleCatalog).Assembly.GetManifestResourceStream("TarkovOverlay.Maps.labyrinth-puzzles.json")
            ?? throw new InvalidOperationException("embedded labyrinth-puzzles.json missing");
        using var r = new StreamReader(s);
        return Load(r.ReadToEnd());
    }

    public static LabyrinthPuzzleCatalog Load(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var credit = root.TryGetProperty("credit", out var cr) && cr.ValueKind == JsonValueKind.String
            ? cr.GetString()!
            : "Labyrinth puzzle positions from tarkov.dev.";
        var entries = new List<RoomEntry>();
        foreach (var r in root.GetProperty("rooms").EnumerateArray())
        {
            int chamber = r.GetProperty("chamber").GetInt32();
            string id = r.GetProperty("id").GetString() ?? $"chamber-{chamber}";
            string name = r.GetProperty("name").GetString() ?? $"Chamber {chamber}";
            string zoneId = r.GetProperty("zoneId").GetString() ?? "";
            var spawn = ReadVec(r.GetProperty("spawn"));
            var steps = new List<LabyrinthStep>();
            foreach (var st in r.GetProperty("steps").EnumerateArray())
            {
                var tags = st.TryGetProperty("markerTags", out var mt) && mt.ValueKind == JsonValueKind.Array
                    ? mt.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                    : new List<string>();
                bool hasPh = st.TryGetProperty("hasPlaceholderMarker", out var hp) && hp.ValueKind == JsonValueKind.True;
                steps.Add(new LabyrinthStep(
                    st.GetProperty("number").GetInt32(),
                    st.GetProperty("id").GetString() ?? $"c{chamber}-s{steps.Count + 1}",
                    st.GetProperty("text").GetString() ?? "",
                    tags,
                    hasPh));
            }

            var rulesEl = r.GetProperty("rules");
            var swList = new List<SwitchRule>();
            if (rulesEl.TryGetProperty("switches", out var swArr) && swArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sw in swArr.EnumerateArray())
                {
                    var kindStr = sw.TryGetProperty("kind", out var k) ? k.GetString() : "Switch";
                    var kind = Enum.TryParse<LabyrinthMarkerKind>(kindStr, true, out var parsed) ? parsed : LabyrinthMarkerKind.Switch;
                    Vec3? fb = sw.TryGetProperty("fallbackPosition", out var fbp) && fbp.ValueKind == JsonValueKind.Object ? ReadVec(fbp) : null;
                    var aliases = sw.TryGetProperty("nameAliases", out var al) && al.ValueKind == JsonValueKind.Array
                        ? al.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!).ToList()
                        : new List<string>();
                    swList.Add(new SwitchRule(
                        Str(sw, "id"),
                        Str(sw, "nameContains"),
                        kind,
                        Str(sw, "label") ?? "Switch",
                        Str(sw, "detail") ?? "",
                        Int(sw, "step"),
                        fb,
                        aliases,
                        Dbl(sw, "positionTolerance")));
                }
            }

            var explicitSpots = new List<Vec3>();
            if (rulesEl.TryGetProperty("toolExplicitSpots", out var tsArr) && tsArr.ValueKind == JsonValueKind.Array)
                foreach (var pt in tsArr.EnumerateArray()) explicitSpots.Add(ReadVec(pt));

            RegionBox? explicitRegion = null;
            if (rulesEl.TryGetProperty("toolExplicitRegion", out var trEl) && trEl.ValueKind == JsonValueKind.Object)
                explicitRegion = new RegionBox(
                    trEl.GetProperty("minX").GetDouble(), trEl.GetProperty("maxX").GetDouble(),
                    trEl.GetProperty("minZ").GetDouble(), trEl.GetProperty("maxZ").GetDouble());

            var fallbackHazards = new List<HazardSpot>();
            if (rulesEl.TryGetProperty("fallbackHazards", out var fhArr) && fhArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var fh in fhArr.EnumerateArray())
                {
                    var pos = ReadVec(fh.GetProperty("position"));
                    var outline = fh.TryGetProperty("outline", out var ol) && ol.ValueKind == JsonValueKind.Array
                        ? ol.EnumerateArray().Select(ReadVec).ToList()
                        : new List<Vec3>();
                    fallbackHazards.Add(new HazardSpot(pos, outline, null, null));
                }
            }

            var placeholders = new List<LabyrinthPlaceholder>();
            if (rulesEl.TryGetProperty("placeholders", out var phArr) && phArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var ph in phArr.EnumerateArray())
                {
                    Vec3? pos = ph.TryGetProperty("position", out var pEl) && pEl.ValueKind == JsonValueKind.Object ? ReadVec(pEl) : null;
                    bool isPh = ph.TryGetProperty("placeholder", out var phFlag) && phFlag.ValueKind == JsonValueKind.True;
                    placeholders.Add(new LabyrinthPlaceholder(
                        chamber,
                        Str(ph, "id") ?? $"c{chamber}-ph",
                        Str(ph, "label") ?? "Passage",
                        Int(ph, "step"),
                        pos,
                        isPh,
                        Str(ph, "note")));
                }
            }

            var rules = new RoomRules(
                Str(rulesEl, "keyItemId"), Str(rulesEl, "keyLabel"), Int(rulesEl, "keyStep"),
                Str(rulesEl, "toolItemId"), Str(rulesEl, "toolLabel"), Int(rulesEl, "toolStep"),
                Dbl(rulesEl, "toolUpstairsY"), explicitRegion, explicitSpots,
                Str(rulesEl, "lockKeyId"), Str(rulesEl, "lockLabel"), Int(rulesEl, "lockStep"),
                swList, Str(rulesEl, "hazardLabel"), Str(rulesEl, "hazardDetail"), fallbackHazards)
            {
                KeyDetail = Str(rulesEl, "keyDetail"),
                ToolDetail = Str(rulesEl, "toolDetail"),
                LockDetail = Str(rulesEl, "lockDetail"),
                HazardStep = Int(rulesEl, "hazardStep"),
            };

            entries.Add(new RoomEntry(new LabyrinthRoomDef(chamber, id, name, zoneId, spawn, steps), rules, placeholders));
        }

        return new LabyrinthPuzzleCatalog(credit, entries);
    }

    private static Vec3 ReadVec(JsonElement e) =>
        new(e.GetProperty("x").GetDouble(), e.GetProperty("y").GetDouble(), e.GetProperty("z").GetDouble());

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static double? Dbl(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private sealed record RegionBox(double MinX, double MaxX, double MinZ, double MaxZ);

    private sealed record SwitchRule(
        string? Id, string? NameContains, LabyrinthMarkerKind Kind,
        string Label, string Detail, int? Step, Vec3? FallbackPosition,
        IReadOnlyList<string>? NameAliases = null, double? PositionTolerance = null);

    private sealed record RoomRules(
        string? KeyItemId, string? KeyLabel, int? KeyStep,
        string? ToolItemId, string? ToolLabel, int? ToolStep,
        double? ToolUpstairsY, RegionBox? ToolExplicitRegion, IReadOnlyList<Vec3> ToolExplicitSpots,
        string? LockKeyId, string? LockLabel, int? LockStep,
        IReadOnlyList<SwitchRule> Switches,
        string? HazardLabel, string? HazardDetail, IReadOnlyList<HazardSpot> FallbackHazards)
    {
        public string? KeyDetail { get; init; }
        public string? ToolDetail { get; init; }
        public string? LockDetail { get; init; }
        public int? HazardStep { get; init; }
    }

    private sealed record RoomEntry(
        LabyrinthRoomDef Room, RoomRules Rules, IReadOnlyList<LabyrinthPlaceholder> Placeholders);
}

/// <summary>
/// Per-raid state for the Labyrinth start-room helper. Locks onto the first detected room in a raid
/// so walking into the center or another chamber does not switch the panel, and resets on a new raid,
/// leaving Labyrinth, or manual room selection.
/// </summary>
public sealed class LabyrinthSession
{
    private readonly LabyrinthPuzzleCatalog _catalog;
    private readonly HashSet<string> _completed = new(StringComparer.Ordinal);
    private string? _lastRaidKey;

    public LabyrinthSession(LabyrinthPuzzleCatalog? catalog = null)
    {
        _catalog = catalog ?? LabyrinthPuzzleCatalog.Default;
    }

    public int? ActiveChamber { get; private set; }
    public bool IsManual { get; private set; }
    public LabyrinthRoomDef? ActiveRoom => ActiveChamber is { } c ? _catalog.ByChamber(c) : null;
    public IReadOnlySet<string> CompletedSteps => _completed;

    /// <summary>
    /// Feeds a player position on <paramref name="mapNormalizedName"/>.
    /// Returns true only when a new start room was just auto-detected and locked.
    /// </summary>
    public bool OnPosition(string? mapNormalizedName, Vec3 position, double maxDistanceMeters = LabyrinthPuzzleCatalog.DefaultDetectRadiusMeters)
    {
        if (!LabyrinthPuzzleCatalog.IsLabyrinth(mapNormalizedName)) return false;
        if (ActiveChamber != null) return false; // locked for this raid
        var detected = _catalog.DetectRoom(position, maxDistanceMeters);
        if (detected == null) return false;
        ActiveChamber = detected.Chamber;
        IsManual = false;
        _completed.Clear();
        return true;
    }

    /// <summary>Manual room picker fallback. Pass null to clear back to auto-detect.</summary>
    public bool SelectManual(int? chamber)
    {
        if (chamber != null && _catalog.ByChamber(chamber.Value) == null) return false;
        bool changed = ActiveChamber != chamber || IsManual != (chamber != null);
        if (ActiveChamber != chamber) _completed.Clear();
        ActiveChamber = chamber;
        IsManual = chamber != null;
        return changed;
    }

    /// <summary>Resets when the shown map changes away from Labyrinth.</summary>
    public bool OnMapChanged(string? mapNormalizedName)
    {
        if (LabyrinthPuzzleCatalog.IsLabyrinth(mapNormalizedName)) return false;
        return Reset();
    }

    /// <summary>Resets when a new raid starts (identified by a distinct raid key).</summary>
    public bool OnRaidKey(string? raidKey)
    {
        if (string.IsNullOrEmpty(raidKey) || string.Equals(raidKey, _lastRaidKey, StringComparison.Ordinal))
            return false;
        _lastRaidKey = raidKey;
        return Reset();
    }

    public bool Reset()
    {
        bool had = ActiveChamber != null || IsManual || _completed.Count > 0;
        ActiveChamber = null;
        IsManual = false;
        _completed.Clear();
        return had;
    }

    public void SetStepCompleted(string stepId, bool completed)
    {
        if (completed) _completed.Add(stepId);
        else _completed.Remove(stepId);
    }

    public bool IsStepCompleted(string stepId) => _completed.Contains(stepId);
}
