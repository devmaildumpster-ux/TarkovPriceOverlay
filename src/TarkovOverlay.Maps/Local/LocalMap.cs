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

    public bool NeedsTerrain => Layers.Any(l => l.Mode == LocalLayerMode.TerrainRelative);

    public List<MapLayerChoice> Choices()
    {
        var list = new List<MapLayerChoice> { new("Auto", null, null) { LocalId = "auto" } };
        foreach (var l in Layers)
            list.Add(new MapLayerChoice(l.Label, null, null) { LocalId = l.Id });
        return list;
    }

    public LocalMapLayer? Layer(string? id) => Layers.FirstOrDefault(l => l.Id == id);

    /// <summary>
    /// The floor picture to draw for the floor drop-down choice <paramref name="localId"/> ("auto", "surface" or a
    /// layer id). Auto follows the last screenshot position on this map (<paramref name="fix"/>), unless automatic
    /// switching is Off; with no position it shows the surface.
    /// </summary>
    public LocalMapLayer Shown(string? localId, Vec3? fix, AutoLayerMode mode)
    {
        if (localId != null && localId != "auto") return Layer(localId) ?? Surface;
        if (mode == AutoLayerMode.Off || fix is not { } p) return Surface;
        return Select(p, mode);
    }

    /// <summary>Floor containing a screenshot position; the surface when no interior or underground layer contains it.</summary>
    public LocalMapLayer Select(Vec3 p, AutoLayerMode mode = AutoLayerMode.All)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)) return Surface;
        double? terrain = null;
        bool terrainRead = false;
        LocalMapLayer? best = null;
        int bestScore = -1;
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
            else if (l.Mode == LocalLayerMode.Absolute) y = p.Y;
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
        return best ?? Surface;
    }

    public MapDefinition CreateDefinition(MapDefinition? standard, string requestedName)
    {
        var r = Registration;
        var key = standard?.Key ?? LocalMapDiscovery.OverlayKey(r.Map);
        if (standard == null && LocalMapDiscovery.Canonical(requestedName) == null) key = requestedName;
        var transform = r.Transform;
        var projection = new MapTransform(transform, 0);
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
            CoordinateRotation = 0,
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
