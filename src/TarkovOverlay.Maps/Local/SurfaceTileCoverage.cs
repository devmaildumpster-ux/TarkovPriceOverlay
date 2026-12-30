using System.Collections.Concurrent;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Local;

/// <summary>A coarser surface tile used where finer detail was not rendered.</summary>
public readonly record struct SurfaceTileRef(LocalTileLevel Level, int Col, int Row);

/// <summary>
/// Separates rendered surface terrain from the dark background that pyramids bake into partially culled tiles.
/// Existing render-version-5 maps are repaired when displayed, without regenerating their tiles.
/// </summary>
public sealed class SurfaceTileCoverage
{
    private static readonly HashSet<string> BorderedMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "woods", "factory", "labs", "lab", "groundzero", "groundzero21", "sandbox", "customs",
        "interchange", "reserve", "shoreline", "streets", "lighthouse",
    };

    private readonly LocalTileLevel[] _levels;
    private readonly int _tileSize, _outer, _finest;
    private readonly bool _filled;
    private readonly ConcurrentDictionary<(int, int, int), bool> _complete = new();
    private readonly ConcurrentDictionary<(int, int, int), IReadOnlyList<MapRect>> _holes = new();

    private SurfaceTileCoverage(LocalTileLevel[] levels, int tileSize, int outer, bool filled)
    {
        _levels = levels;
        _tileSize = tileSize;
        _outer = outer;
        _finest = levels.Length - 1;
        _filled = filled;
    }

    public static SurfaceTileCoverage? Create(LocalTilePyramid pyramid)
    {
        var layer = pyramid.Layer("surface");
        if (layer == null || layer.Transparent || layer.Levels.Count < 2) return null;
        var levels = layer.Levels.OrderBy(l => l.Level).ToArray();
        for (int i = 0; i < levels.Length; i++)
            if (levels[i].Level != i) return null;

        bool filled = layer.FilledOuterLevel is int f && f >= 0 && f < levels.Length - 1;
        int outer;
        if (filled) outer = layer.FilledOuterLevel!.Value;
        else
        {
            if (pyramid.RenderVersion < 5 || pyramid.MapName is not { } map) return null;
            var normalized = new string(map.Where(char.IsLetterOrDigit).ToArray());
            if (!BorderedMaps.Contains(normalized)) return null;
            outer = 0;
            for (int i = 0; i < levels.Length - 1; i++)
                if (levels[i].Size <= 9000) outer = i;
        }
        return new SurfaceTileCoverage(levels, pyramid.TileSize, outer, filled);
    }

    private bool InBounds(int z, int c, int r)
    {
        var l = _levels[z];
        int cols = Math.Min(l.Cols, (l.Size + _tileSize - 1) / _tileSize);
        int rows = Math.Min(l.Rows, (l.Size + _tileSize - 1) / _tileSize);
        return c >= 0 && r >= 0 && c < cols && r < rows;
    }

    /// <summary>True when every part of this existing tile contains rendered terrain (or genuinely empty background).</summary>
    public bool IsComplete(int z, int c, int r)
    {
        if (z < 0 || z >= _levels.Length || !InBounds(z, c, r) || !_levels[z].Has(c, r)) return false;
        var key = (z, c, r);
        if (_complete.TryGetValue(key, out var cached)) return cached;
        bool result = true;
        if (!_filled && z < _finest)
        {
            int children = 0;
            for (int dy = 0; dy < 2; dy++)
                for (int dx = 0; dx < 2; dx++)
                    if (_levels[z + 1].Has(c * 2 + dx, r * 2 + dy)) children++;
            // The original version-5 generator re-rendered outer tiles only when an immediate child was absent.
            if (!(z == _outer && children < 4))
            {
                for (int dy = 0; dy < 2 && result; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int cc = c * 2 + dx, rr = r * 2 + dy;
                        if (InBounds(z + 1, cc, rr) && !IsComplete(z + 1, cc, rr)) { result = false; break; }
                    }
            }
        }
        _complete[key] = result;
        return result;
    }

    /// <summary>Baked background regions of an existing tile, in fractions of the full (untrimmed) tile.</summary>
    public IReadOnlyList<MapRect> Holes(int z, int c, int r) =>
        _holes.GetOrAdd((z, c, r), k =>
        {
            var holes = new List<MapRect>();
            if (_levels[k.Item1].Has(k.Item2, k.Item3)) Walk(k.Item1, k.Item2, k.Item3, k.Item1, k.Item2, k.Item3, holes);
            return holes;
        });

    private void Walk(int z0, int c0, int r0, int z, int c, int r, List<MapRect> holes)
    {
        if (IsComplete(z, c, r)) return;
        if (z == _finest || !_levels[z].Has(c, r))
        {
            int shift = z - z0;
            double scale = 1.0 / (1 << shift);
            holes.Add(new MapRect((c - (c0 << shift)) * scale, (r - (r0 << shift)) * scale, scale, scale));
            return;
        }
        for (int dy = 0; dy < 2; dy++)
            for (int dx = 0; dx < 2; dx++)
            {
                int cc = c * 2 + dx, rr = r * 2 + dy;
                if (InBounds(z + 1, cc, rr)) Walk(z0, c0, r0, z + 1, cc, rr, holes);
            }
    }

    /// <summary>A coarser tile that contains terrain for this cell's missing areas; null means use the overview.</summary>
    public SurfaceTileRef? Fallback(int z, int c, int r)
    {
        if (IsComplete(z, c, r)) return null;
        if (_filled)
        {
            // Existing tiles in newly generated pyramids are complete; only absent tiles need a fallback.
            if (_levels[z].Has(c, r)) return null;
            for (int a = z - 1; a >= 0; a--)
            {
                int ac = c >> (z - a), ar = r >> (z - a);
                if (_levels[a].Has(ac, ar)) return new SurfaceTileRef(_levels[a], ac, ar);
            }
            return null;
        }
        if (z <= _outer) return null;
        int oc = c >> (z - _outer), orow = r >> (z - _outer);
        return IsComplete(_outer, oc, orow) ? new SurfaceTileRef(_levels[_outer], oc, orow) : null;
    }
}
