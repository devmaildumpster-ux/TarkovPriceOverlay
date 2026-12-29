using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Settings;

namespace TarkovOverlay.Maps.Local;

/// <summary>Registration of a locally rendered image. North (-Z) is up; west (+X) is left.</summary>
public sealed record LocalMapRegistration(string Map, int Width, int Height, double MinX, double MaxX, double MinZ, double MaxZ)
{
    public MapPoint ToPixel(double x, double z) =>
        new((MaxX - x) / (MaxX - MinX) * Width, (z - MinZ) / (MaxZ - MinZ) * Height);

    public (double X, double Z) ToWorld(MapPoint p) =>
        (MaxX - p.X / Width * (MaxX - MinX), MinZ + p.Y / Height * (MaxZ - MinZ));

    /// <summary>Logical map units keep zoom and label sizes comparable to the standard drawings.</summary>
    public double Unit => 512.0 / Math.Max(Width, Height);

    public double[] Transform
    {
        get
        {
            double sx = Width / (MaxX - MinX) * Unit, sy = Height / (MaxZ - MinZ) * Unit;
            return new[] { -sx, sx * MaxX, -sy, -sy * MinZ };
        }
    }

    public MapRect Place(MapRect pixels) => new(pixels.X * Unit, pixels.Y * Unit, pixels.Width * Unit, pixels.Height * Unit);

    /// <summary>Default tarkov.dev coordinateRotation when no standard definition is loaded.</summary>
    public static double DefaultCoordinateRotation(string? map) => LocalMapDiscovery.Canonical(map) switch
    {
        "factory" => 90,
        "labs" => 270,
        "the-labyrinth" => 270,
        _ => 180,
    };

    public static int NormalizeQuarterTurn(double degrees)
    {
        int q = (int)Math.Round(degrees / 90.0) % 4;
        if (q < 0) q += 4;
        return q * 90;
    }

    /// <summary>
    /// Clockwise rotation (0, 90, 180 or 270 degrees) needed to turn the generator's native image
    /// (-Z up, +X left, which matches tarkov.dev coordinateRotation 180) into the standard drawing's orientation.
    /// </summary>
    public static int DisplayRotationCw(string? map, MapDefinition? standard)
    {
        double target = standard?.CoordinateRotation ?? DefaultCoordinateRotation(map);
        return NormalizeQuarterTurn(180.0 - target);
    }

    public (int Width, int Height) DisplaySize(int displayRotationCw) =>
        NormalizeQuarterTurn(displayRotationCw) is 90 or 270 ? (Height, Width) : (Width, Height);

    public MapRect DisplayPlacement(int displayRotationCw)
    {
        var (dw, dh) = DisplaySize(displayRotationCw);
        return new MapRect(0, 0, dw * Unit, dh * Unit);
    }

    /// <summary>
    /// MapTransform parameters (Transform, CoordinateRotation) that project world (x, z) directly into
    /// display map space after rotating the native image clockwise by <paramref name="displayRotationCw"/>.
    /// </summary>
    public (double[] Transform, double CoordinateRotation) TransformForRotation(int displayRotationCw)
    {
        double sx = Width / (MaxX - MinX) * Unit, sz = Height / (MaxZ - MinZ) * Unit;
        return NormalizeQuarterTurn(displayRotationCw) switch
        {
            90 => (new[] { sz, sz * MaxZ, sx, sx * MaxX }, 90.0),
            180 => (new[] { sx, -sx * MinX, sz, sz * MaxZ }, 0.0),
            270 => (new[] { sz, -sz * MinZ, sx, -sx * MinX }, 270.0),
            _ => (Transform, 0.0),
        };
    }

    /// <summary>Maps a rectangle in rotated display pixels back into native registration pixels.</summary>
    public MapRect DisplayRectToNative(MapRect displayPx, int displayRotationCw)
    {
        double dx0 = displayPx.X, dy0 = displayPx.Y, dx1 = displayPx.Right, dy1 = displayPx.Bottom;
        return NormalizeQuarterTurn(displayRotationCw) switch
        {
            90 => new MapRect(dy0, Height - dx1, dy1 - dy0, dx1 - dx0),
            180 => new MapRect(Width - dx1, Height - dy1, dx1 - dx0, dy1 - dy0),
            270 => new MapRect(Width - dy1, dx0, dy1 - dy0, dx1 - dx0),
            _ => displayPx,
        };
    }

    public static LocalMapRegistration Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var b = LocalMap.Obj(r, "world_bounds");
        int w = LocalMap.Int(r, "width"), h = LocalMap.Int(r, "height");
        var reg = new LocalMapRegistration(LocalMap.Str(r, "map"), w, h,
            LocalMap.Num(b, "min_x"), LocalMap.Num(b, "max_x"), LocalMap.Num(b, "min_z"), LocalMap.Num(b, "max_z"));
        if (w <= 0 || h <= 0 || w > 16384 || h > 16384 || (long)w * h > 8192L * 8192L)
            throw new FormatException("unsupported local map image size");
        if (!(reg.MaxX > reg.MinX && reg.MaxZ > reg.MinZ))
            throw new FormatException("invalid local map bounds");
        if (r.TryGetProperty("orientation", out var o) && o.ValueKind == JsonValueKind.Object)
        {
            if (o.TryGetProperty("north", out var n) && n.ValueKind == JsonValueKind.String && !(n.GetString() ?? "").StartsWith("-Z", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("unsupported local map orientation");
            if (o.TryGetProperty("west", out var we) && we.ValueKind == JsonValueKind.String && !(we.GetString() ?? "").StartsWith("+X", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("unsupported local map orientation");
        }
        return reg;
    }
}

public enum LocalLayerMode { Surface, TerrainRelative, Absolute }

public sealed record LocalFootprint(double MinX, double MinZ, double MaxX, double MaxZ)
{
    public bool Contains(double x, double z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;
}

public sealed record LocalMapLayer(string Id, string Name, string File, LocalLayerMode Mode, MapRect PixelRect,
    double PlayerYMin, double PlayerYMax, IReadOnlyList<LocalFootprint> Footprints)
{
    public bool IsSurface => Mode == LocalLayerMode.Surface;
    public bool IsUnderground => !IsSurface && (Id.Contains("underground", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("underground", StringComparison.OrdinalIgnoreCase));
    public double? ClipYMin { get; init; }
    public double? ClipYMax { get; init; }
    public double? CoveragePct { get; init; }

    public string Label
    {
        get
        {
            if (IsSurface) return "Surface";
            if (IsUnderground && Id.Equals("underground", StringComparison.OrdinalIgnoreCase)) return "Underground";
            var m = Regex.Match(Id, @"^floor[_-]?(\d+)$", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value + "F" : Name;
        }
    }
}

public sealed class LocalMap
{
    public required LocalMapRegistration Registration { get; init; }
    public required string Directory { get; init; }
    public required string SurfaceFile { get; init; }
    public required LocalMapLayer Surface { get; init; }
    public required IReadOnlyList<LocalMapLayer> Layers { get; init; }
    public LocalTerrain? Terrain { get; init; }
    public string? Warning { get; init; }
    /// <summary>Tiled detail pyramid (&lt;map&gt;_tiles.json) when the renderer wrote one; null = legacy single PNGs.</summary>
    public LocalTilePyramid? Tiles { get; init; }
    /// <summary>True for fully indoor maps (Factory, Labs, The Labyrinth) whose unclipped surface pass is a roof.</summary>
    public bool IsIndoor { get; init; }
    /// <summary>True when the surface image itself is already a ground-floor cutaway (generator render_version &gt;= 2).</summary>
    public bool SurfaceIsGround { get; init; }
    /// <summary>Generator render_version from the manifest (0 for older manifests without one).</summary>
    public int RenderVersion { get; init; }
    /// <summary>Layer shown by default (no position, Auto off, or fallback). Main ground floor for legacy indoor renders; Surface otherwise.</summary>
    public LocalMapLayer? DefaultLayer { get; init; }

    public LocalMapLayer EffectiveDefault => DefaultLayer ?? Surface;
    public bool HideRoofSurface => IsIndoor && !SurfaceIsGround && DefaultLayer != null && DefaultLayer != Surface;

    public bool NeedsTerrain => Layers.Any(l => l.Mode == LocalLayerMode.TerrainRelative);

    public List<MapLayerChoice> Choices()
    {
        var list = new List<MapLayerChoice> { new("Auto", null, null) { LocalId = "auto" } };
        foreach (var l in Layers)
        {
            if (l.IsSurface && HideRoofSurface) continue;
            list.Add(new MapLayerChoice(l.Label, null, null) { LocalId = l.Id });
        }
        return list;
    }

    public LocalMapLayer? Layer(string? id) => Layers.FirstOrDefault(l => l.Id == id);

    /// <summary>
    /// The floor picture to draw for the floor drop-down choice <paramref name="localId"/> ("auto", "surface" or a
    /// layer id). Auto follows the last screenshot position on this map (<paramref name="fix"/>), unless automatic
    /// switching is Off; with no position it shows the default layer (ground floor on legacy indoor maps, else surface).
    /// </summary>
    public LocalMapLayer Shown(string? localId, Vec3? fix, AutoLayerMode mode)
    {
        if (localId != null && localId != "auto")
        {
            if (localId == "surface" && HideRoofSurface) return EffectiveDefault;
            return Layer(localId) ?? EffectiveDefault;
        }
        if (mode == AutoLayerMode.Off || fix is not { } p) return EffectiveDefault;
        return Select(p, mode);
    }

    /// <summary>
    /// Floor containing a screenshot position; bridges vertical gaps between indoor (abs_y) floor bands so Auto
    /// never falls back to a roof inside the building.
    /// </summary>
    public LocalMapLayer Select(Vec3 p, AutoLayerMode mode = AutoLayerMode.All)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)) return EffectiveDefault;
        double? terrain = null;
        bool terrainRead = false;
        LocalMapLayer? best = null;
        int bestScore = -1;
        List<LocalMapLayer>? absInFootprint = null;
        foreach (var l in Layers)
        {
            if (l.IsSurface) continue;
            if (mode == AutoLayerMode.Underground && !l.IsUnderground) continue;
            if (!l.Footprints.Any(f => f.Contains(p.X, p.Z))) continue;
            double y;
            if (l.Mode == LocalLayerMode.TerrainRelative)
            {
                if (!terrainRead) { terrain = Terrain?.HeightAt(p.X, p.Z); terrainRead = true; }
                if (terrain is not { } t || !double.IsFinite(t)) continue;
                y = p.Y - t;
            }
            else if (l.Mode == LocalLayerMode.Absolute)
            {
                y = p.Y;
                (absInFootprint ??= new List<LocalMapLayer>()).Add(l);
            }
            else continue;
            if (!(y >= l.PlayerYMin && y < l.PlayerYMax)) continue;

            // Indoor floor bands overlap slightly. Prefer the band whose rendered slice contains the player,
            // then the upper floor, whose lower edge starts just below the player's feet.
            int score = l.ClipYMin is { } lo && l.ClipYMax is { } hi ? (y >= lo && y <= hi ? 1 : 0) : 1;
            if (best == null || score > bestScore ||
                (score == bestScore && l.Mode == LocalLayerMode.Absolute && best.Mode == LocalLayerMode.Absolute && l.PlayerYMin > best.PlayerYMin))
            {
                best = l;
                bestScore = score;
            }
        }
        if (best != null) return best;

        // Close vertical gaps between indoor (abs_y) floor bands: choose the nearest floor below,
        // or the lowest floor if the player is below all bands.
        if (mode != AutoLayerMode.Underground)
        {
            var candidates = absInFootprint;
            if ((candidates == null || candidates.Count == 0) && IsIndoor)
                candidates = Layers.Where(l => !l.IsSurface && l.Mode == LocalLayerMode.Absolute).ToList();
            if (candidates is { Count: > 0 })
            {
                LocalMapLayer? below = null;
                foreach (var l in candidates)
                {
                    if (l.PlayerYMin <= p.Y && (below == null || l.PlayerYMax > below.PlayerYMax ||
                        (l.PlayerYMax == below.PlayerYMax && l.PlayerYMin > below.PlayerYMin)))
                        below = l;
                }
                if (below != null) return below;
                // Below every floor band: pick the lowest floor.
                return candidates.OrderBy(l => l.PlayerYMin).First();
            }
        }

        return EffectiveDefault;
    }

    public MapDefinition CreateDefinition(MapDefinition? standard, string requestedName)
    {
        var r = Registration;
        var key = standard?.Key ?? LocalMapDiscovery.OverlayKey(r.Map);
        if (standard == null && LocalMapDiscovery.Canonical(requestedName) == null) key = requestedName;
        int rotCw = LocalMapRegistration.DisplayRotationCw(r.Map, standard);
        var (transform, coordRot) = r.TransformForRotation(rotCw);
        var projection = new MapTransform(transform, coordRot);
        var labels = standard?.Labels ?? Array.Empty<MapLabel>();
        if (standard != null && labels.Count > 0)
        {
            // Rotate labels with the change of orientation between the two drawings.
            double delta = Compass.CompassMath.MapNorthYaw(standard.Projection) - Compass.CompassMath.MapNorthYaw(projection);
            labels = labels.Select(l => l with { Rotation = l.Rotation + delta }).ToList();
        }
        return new MapDefinition
        {
            Key = key,
            GroupName = standard?.GroupName ?? key,
            AltMaps = standard?.AltMaps ?? Array.Empty<string>(),
            Transform = transform,
            CoordinateRotation = coordRot,
            LocalDisplayRotationCw = rotCw,
            Bounds = new IReadOnlyList<double>[] { new[] { r.MinX, r.MinZ }, new[] { r.MaxX, r.MaxZ } },
            HeightRange = standard?.HeightRange,
            Labels = labels,
            Local = this,
        };
    }

    internal static JsonElement Obj(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object) return v;
        throw new FormatException($"local map: missing {name}");
    }
    internal static string Str(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s) return s;
        throw new FormatException($"local map: missing {name}");
    }
    internal static double Num(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)) return d;
        throw new FormatException($"local map: invalid {name}");
    }
    internal static int Int(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var d)) return d;
        throw new FormatException($"local map: invalid {name}");
    }
    internal static double[] Arr(JsonElement e, int count)
    {
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() != count) throw new FormatException("local map: invalid array");
        var a = new double[count];
        int i = 0;
        foreach (var v in e.EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out a[i]) || !double.IsFinite(a[i])) throw new FormatException("local map: invalid number");
            i++;
        }
        return a;
    }
}
