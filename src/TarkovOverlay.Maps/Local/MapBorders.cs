using System.Text.Json;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Local;

/// <summary>
/// Playable map border outlines for locally rendered maps. The outlines come from TarkovLootDesk (used with permission)
/// and are stored as closed polygons in world X/Z metres. Ten classic maps have outlines; End of the Line has none.
/// </summary>
public static class MapBorders
{
    public const string ResourceName = "TarkovOverlay.Maps.map-borders.json";
    public const string Credit = "Playable map border outlines from TarkovLootDesk, used with permission.";

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<(double X, double Z)>>>> Data =
        new(LoadEmbedded, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Canonical renderer keys that have border outlines.</summary>
    public static IReadOnlyCollection<string> Maps => Data.Value.Keys.ToArray();

    /// <summary>Border outline polygons (world X/Z) for a map name or overlay key; empty when the map has none.</summary>
    public static IReadOnlyList<IReadOnlyList<(double X, double Z)>> ForMap(string? map)
    {
        var key = LocalMapDiscovery.Canonical(map);
        return key != null && Data.Value.TryGetValue(key, out var shapes) ? shapes : Array.Empty<IReadOnlyList<(double X, double Z)>>();
    }

    /// <summary>Border outlines projected into the map's logical coordinates with its own transform/registration.</summary>
    public static IReadOnlyList<IReadOnlyList<MapPoint>> Project(string? map, MapTransform projection)
    {
        var shapes = ForMap(map);
        if (shapes.Count == 0) return Array.Empty<IReadOnlyList<MapPoint>>();
        var result = new List<IReadOnlyList<MapPoint>>(shapes.Count);
        foreach (var s in shapes)
        {
            var pts = new MapPoint[s.Count];
            for (int i = 0; i < s.Count; i++) pts[i] = projection.ToMap(s[i].X, s[i].Z);
            result.Add(pts);
        }
        return result;
    }

    /// <summary>Parses the border file: { "maps": { "woods": [ [[x, z], ...], ... ], ... } }.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<(double X, double Z)>>> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var maps = new Dictionary<string, IReadOnlyList<IReadOnlyList<(double X, double Z)>>>(StringComparer.Ordinal);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("maps", out var m) || m.ValueKind != JsonValueKind.Object)
            throw new FormatException("map borders: missing maps");
        foreach (var entry in m.EnumerateObject())
        {
            var key = LocalMapDiscovery.Canonical(entry.Name) ?? throw new FormatException($"map borders: unknown map {entry.Name}");
            if (entry.Value.ValueKind != JsonValueKind.Array) throw new FormatException("map borders: invalid shapes");
            var shapes = new List<IReadOnlyList<(double X, double Z)>>();
            foreach (var shape in entry.Value.EnumerateArray())
            {
                if (shape.ValueKind != JsonValueKind.Array) throw new FormatException("map borders: invalid shape");
                var pts = new List<(double X, double Z)>();
                foreach (var p in shape.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Array || p.GetArrayLength() != 2) throw new FormatException("map borders: invalid point");
                    double x = p[0].GetDouble(), z = p[1].GetDouble();
                    if (!double.IsFinite(x) || !double.IsFinite(z)) throw new FormatException("map borders: invalid coordinate");
                    pts.Add((x, z));
                }
                if (pts.Count >= 3) shapes.Add(pts);
            }
            maps[key] = shapes;
        }
        return maps;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<(double X, double Z)>>> LoadEmbedded()
    {
        try
        {
            using var s = typeof(MapBorders).Assembly.GetManifestResourceStream(ResourceName);
            if (s == null) return new Dictionary<string, IReadOnlyList<IReadOnlyList<(double X, double Z)>>>();
            using var r = new StreamReader(s);
            return Parse(r.ReadToEnd());
        }
        catch (Exception ex) when (ex is JsonException or FormatException or IOException or InvalidOperationException)
        {
            return new Dictionary<string, IReadOnlyList<IReadOnlyList<(double X, double Z)>>>();
        }
    }
}
