using System.Text.Json;
using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Local;

/// <summary>One zoom level of one layer in a tiled local map pyramid.</summary>
public sealed class LocalTileLevel
{
    public required int Level { get; init; }
    /// <summary>Full level image size in pixels (square).</summary>
    public required int Size { get; init; }
    public required int Cols { get; init; }
    public required int Rows { get; init; }
    public double PixelsPerMeter { get; init; }
    /// <summary>Tiles that exist on disk, packed as ((long)col &lt;&lt; 32) | row.</summary>
    public required HashSet<long> Tiles { get; init; }
    /// <summary>Optional subset of <see cref="Tiles"/> saved as JPEG on an otherwise PNG floor layer.</summary>
    public HashSet<long>? JpgTiles { get; init; }

    public static long Key(int col, int row) => ((long)col << 32) | (uint)row;
    public bool Has(int col, int row) => Tiles.Contains(Key(col, row));
    public bool IsJpg(int col, int row) => JpgTiles != null && JpgTiles.Contains(Key(col, row));
}

public sealed class LocalTileLayer
{
    public required string Id { get; init; }
    public bool Transparent { get; init; }
    /// <summary>Tile image extension: "jpg" or "png" (legacy manifests without ext are PNG).</summary>
    public string Ext { get; init; } = "png";
    /// <summary>Optional small overview of a floor layer (cropped like the layer PNG), relative to the map folder.</summary>
    public string? Overview { get; init; }
    /// <summary>Where the floor overview sits, in registration pixels.</summary>
    public MapRect? PixelRect { get; init; }
    /// <summary>Coarsest first.</summary>
    public required IReadOnlyList<LocalTileLevel> Levels { get; init; }
    /// <summary>Outer level used by the generator to fill every existing surface tile; null for older pyramids.</summary>
    public int? FilledOuterLevel { get; init; }
}

/// <summary>
/// Parsed &lt;map&gt;_tiles.json written by the local renderer (--tiles): a small overview plus 512 px detail tiles per
/// layer and zoom level. Tile coordinates use the same registration pixels as the 8192 px render (west +X left,
/// north -Z top), so placement uses the existing registration.
/// </summary>
public sealed class LocalTilePyramid
{
    public required string Directory { get; init; }
    public required int TileSize { get; init; }
    public required string OverviewFile { get; init; }
    public required int OverviewWidth { get; init; }
    public required int OverviewHeight { get; init; }
    public required int RegistrationWidth { get; init; }
    public required int RegistrationHeight { get; init; }
    public required IReadOnlyDictionary<string, LocalTileLayer> Layers { get; init; }
    /// <summary>Generator render_version from the manifest (0 for older manifests without one).</summary>
    public int RenderVersion { get; init; }
    /// <summary>Map id recorded by the generator, when present.</summary>
    public string? MapName { get; init; }

    public LocalTileLayer? Layer(string id) => Layers.TryGetValue(id, out var l) ? l : null;

    public string TileExtension(string layerId, int level, int col, int row)
    {
        var layer = Layer(layerId);
        if (layer == null) return "png";
        foreach (var lv in layer.Levels)
            if (lv.Level == level)
                return lv.IsJpg(col, row) ? "jpg" : layer.Ext;
        return layer.Ext;
    }

    public string TileRelativePath(string layerId, int level, int col, int row) =>
        Path.Combine("tiles", layerId, "z" + level, col + "_" + row + "." + TileExtension(layerId, level, col, row));

    public string TilePath(string layerId, int level, int col, int row) =>
        Path.Combine(Directory, TileRelativePath(layerId, level, col, row));

    public string PathOf(string relative) => Path.Combine(Directory, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Loads the manifest if present and consistent with the registration; null otherwise (legacy single PNG).</summary>
    public static LocalTilePyramid? TryLoad(string dir, string map, LocalMapRegistration reg)
    {
        try
        {
            var file = Path.Combine(dir, map + "_tiles.json");
            if (!File.Exists(file))
            {
                var any = System.IO.Directory.Exists(dir) ? System.IO.Directory.GetFiles(dir, "*_tiles.json") : Array.Empty<string>();
                if (any.Length != 1) return null;
                file = any[0];
            }
            return Parse(LocalMapDiscovery.ReadJson(file), Path.GetFullPath(dir), reg);
        }
        catch (Exception ex) when (LocalMapDiscovery.IsFileError(ex)) { return null; }
    }

    public static LocalTilePyramid Parse(string json, string dir, LocalMapRegistration reg)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new FormatException("tiles manifest is not an object");
        if (r.TryGetProperty("format", out var fmt) && fmt.ValueKind == JsonValueKind.String && fmt.GetString() != "tarkov-overlay-tiles")
            throw new FormatException("unknown tiles manifest format");
        int tile = LocalMap.Int(r, "tile_size");
        if (tile < 64 || tile > 2048) throw new FormatException("unsupported tile size");
        var ov = LocalMap.Obj(r, "overview");
        string ovFile = SafeRelative(LocalMap.Str(ov, "file"));
        int ovW = LocalMap.Int(ov, "width"), ovH = LocalMap.Int(ov, "height");
        if (ovW <= 0 || ovH <= 0 || ovW > 4096 || ovH > 4096) throw new FormatException("unsupported overview size");
        if (!File.Exists(Path.Combine(dir, ovFile))) throw new FormatException("overview image is missing");

        int regW = reg.Width, regH = reg.Height;
        if (r.TryGetProperty("registration", out var rj) && rj.ValueKind == JsonValueKind.Object)
        {
            if (rj.TryGetProperty("width", out var rw) && rw.ValueKind == JsonValueKind.Number && rw.TryGetInt32(out var w) && w > 0 && w != reg.Width)
                throw new FormatException("tiles manifest does not match the registration");
            if (rj.TryGetProperty("height", out var rh) && rh.ValueKind == JsonValueKind.Number && rh.TryGetInt32(out var h) && h > 0 && h != reg.Height)
                throw new FormatException("tiles manifest does not match the registration");
        }
        if (r.TryGetProperty("world_bounds", out var wb) && wb.ValueKind == JsonValueKind.Object)
        {
            if (Math.Abs(LocalMap.Num(wb, "min_x") - reg.MinX) > 0.01 || Math.Abs(LocalMap.Num(wb, "max_x") - reg.MaxX) > 0.01 ||
                Math.Abs(LocalMap.Num(wb, "min_z") - reg.MinZ) > 0.01 || Math.Abs(LocalMap.Num(wb, "max_z") - reg.MaxZ) > 0.01)
                throw new FormatException("tiles manifest has different bounds");
        }

        var layers = new Dictionary<string, LocalTileLayer>(StringComparer.Ordinal);
        if (!r.TryGetProperty("layers", out var ls) || ls.ValueKind != JsonValueKind.Object) throw new FormatException("tiles manifest has no layers");
        foreach (var lp in ls.EnumerateObject())
        {
            var id = lp.Name;
            if (!IsSafeName(id) || lp.Value.ValueKind != JsonValueKind.Object) continue;
            var lv = lp.Value;
            var levels = new List<LocalTileLevel>();
            if (lv.TryGetProperty("levels", out var la) && la.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in la.EnumerateArray())
                {
                    try
                    {
                        int level = LocalMap.Int(e, "level"), size = LocalMap.Int(e, "size");
                        if (level < 0 || level > 32 || size <= 0 || size > 131072) continue;
                        int cols = (size + tile - 1) / tile, rows = cols;
                        if (e.TryGetProperty("cols", out var cc) && cc.ValueKind == JsonValueKind.Number && cc.TryGetInt32(out var c) && c > 0) cols = c;
                        if (e.TryGetProperty("rows", out var rr) && rr.ValueKind == JsonValueKind.Number && rr.TryGetInt32(out var rw2) && rw2 > 0) rows = rw2;
                        var set = new HashSet<long>();
                        if (e.TryGetProperty("tiles", out var ta) && ta.ValueKind == JsonValueKind.Array)
                            foreach (var t in ta.EnumerateArray())
                            {
                                if (t.ValueKind != JsonValueKind.String) continue;
                                var parts = (t.GetString() ?? "").Split('_');
                                if (parts.Length == 2 && int.TryParse(parts[0], out var tc) && int.TryParse(parts[1], out var tr)
                                    && tc >= 0 && tr >= 0 && tc < cols && tr < rows)
                                    set.Add(LocalTileLevel.Key(tc, tr));
                            }
                        HashSet<long>? jpgSet = null;
                        if (e.TryGetProperty("jpg_tiles", out var jta) && jta.ValueKind == JsonValueKind.Array)
                        {
                            var js = new HashSet<long>();
                            foreach (var t in jta.EnumerateArray())
                            {
                                if (t.ValueKind != JsonValueKind.String) continue;
                                var parts = (t.GetString() ?? "").Split('_');
                                if (parts.Length == 2 && int.TryParse(parts[0], out var tc) && int.TryParse(parts[1], out var tr)
                                    && tc >= 0 && tr >= 0 && tc < cols && tr < rows)
                                    js.Add(LocalTileLevel.Key(tc, tr));
                            }
                            if (js.Count > 0) jpgSet = js;
                        }
                        double ppm = e.TryGetProperty("pixels_per_meter", out var pm) && pm.ValueKind == JsonValueKind.Number && pm.TryGetDouble(out var p) ? p : 0;
                        levels.Add(new LocalTileLevel { Level = level, Size = size, Cols = cols, Rows = rows, PixelsPerMeter = ppm, Tiles = set, JpgTiles = jpgSet });
                    }
                    catch (FormatException) { }
                }
            }
            levels.Sort((a, b) => a.Size.CompareTo(b.Size));
            string? lov = null;
            if (lv.TryGetProperty("overview", out var lo) && lo.ValueKind == JsonValueKind.String && lo.GetString() is { Length: > 0 } los)
            {
                try { var rel = SafeRelative(los); if (File.Exists(Path.Combine(dir, rel))) lov = rel; } catch (FormatException) { }
            }
            MapRect? prect = null;
            if (lv.TryGetProperty("pixel_rect", out var pr) && pr.ValueKind == JsonValueKind.Array && pr.GetArrayLength() == 4)
            {
                try { var a = LocalMap.Arr(pr, 4); if (a[2] > 0 && a[3] > 0) prect = new MapRect(a[0], a[1], a[2], a[3]); } catch (FormatException) { }
            }
            bool transparent = lv.TryGetProperty("transparent", out var tr2) && tr2.ValueKind == JsonValueKind.True;
            string ext = "png";
            if (lv.TryGetProperty("ext", out var ev))
            {
                ext = ev.ValueKind == JsonValueKind.String ? ev.GetString() ?? "" : "";
                if (ext is not ("png" or "jpg")) throw new FormatException("unsupported tile image format");
            }
            int? filledOuter = null;
            if (id == "surface" && lv.TryGetProperty("outer_fill_complete", out var of) && of.ValueKind == JsonValueKind.True
                && lv.TryGetProperty("outer_level", out var ol) && ol.ValueKind == JsonValueKind.Number && ol.TryGetInt32(out var oi))
                filledOuter = oi;
            layers[id] = new LocalTileLayer { Id = id, Transparent = transparent, Ext = ext, Overview = lov, PixelRect = prect, Levels = levels, FilledOuterLevel = filledOuter };
        }
        if (!layers.ContainsKey("surface")) throw new FormatException("tiles manifest has no surface layer");
        int renderVersion = r.TryGetProperty("render_version", out var rv) && rv.ValueKind == JsonValueKind.Number && rv.TryGetInt32(out var rvi) ? rvi : 0;
        return new LocalTilePyramid
        {
            RenderVersion = renderVersion,
            MapName = r.TryGetProperty("map", out var mn) && mn.ValueKind == JsonValueKind.String ? mn.GetString() : null,
            Directory = dir, TileSize = tile, OverviewFile = Path.Combine(dir, ovFile), OverviewWidth = ovW, OverviewHeight = ovH,
            RegistrationWidth = regW, RegistrationHeight = regH, Layers = layers,
        };
    }

    internal static bool IsSafeName(string s) => s.Length > 0 && s.Length <= 64 && s.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-');

    internal static string SafeRelative(string rel)
    {
        var s = rel.Replace('\\', '/');
        if (s.StartsWith('/') || s.Contains(':') || s.Split('/').Any(p => p == ".." || p.Length == 0))
            throw new FormatException("tile file must be inside the map folder");
        return s.Replace('/', Path.DirectorySeparatorChar);
    }
}

/// <summary>A range of tile columns/rows, inclusive. Empty when Col1 &lt; Col0.</summary>
public readonly record struct TileRange(int Col0, int Col1, int Row0, int Row1)
{
    public static readonly TileRange Empty = new(0, -1, 0, -1);
    public bool IsEmpty => Col1 < Col0 || Row1 < Row0;
    public int Count => IsEmpty ? 0 : (Col1 - Col0 + 1) * (Row1 - Row0 + 1);
    public bool Contains(int col, int row) => col >= Col0 && col <= Col1 && row >= Row0 && row <= Row1;
}

/// <summary>Viewport → tile math for the tiled local map pyramid (pure, unit tested).</summary>
public static class TileViewportMath
{
    /// <summary>
    /// Picks the coarsest level whose pixels are at least as dense as the screen (one level pixel per screen pixel),
    /// or the finest level when even that is magnified. Returns null when the overview is sharp enough, or when no
    /// level is sharper than the overview.
    /// </summary>
    /// <param name="screenPxPerRegPx">Screen pixels per registration pixel (view scale × registration unit).</param>
    public static LocalTileLevel? SelectLevel(LocalTileLayer layer, double screenPxPerRegPx, int registrationWidth, int overviewWidth, double tolerance = 1.0)
    {
        if (layer.Levels.Count == 0 || !(screenPxPerRegPx > 0) || registrationWidth <= 0) return null;
        double overviewDensity = (double)overviewWidth / registrationWidth; // overview pixels per registration pixel
        if (overviewDensity > 0 && screenPxPerRegPx / overviewDensity <= tolerance) return null; // overview pixel covers <= 1 screen px (within tolerance)
        LocalTileLevel? best = null;
        foreach (var l in layer.Levels)
        {
            if (l.Size <= overviewWidth) continue;
            double density = (double)l.Size / registrationWidth;
            best = l;
            if (density > 0 && screenPxPerRegPx / density <= tolerance) break; // coarsest level that is sharp enough
        }
        return best;
    }

    /// <summary>Visible part of the registration image, in registration pixels, for a view transform.</summary>
    /// <param name="unit">Map units per registration pixel (registration.Unit).</param>
    public static MapRect VisibleRegistrationRect(double viewW, double viewH, double scale, double ox, double oy, double unit)
    {
        if (!(scale > 0) || !(unit > 0)) return new MapRect(0, 0, 0, 0);
        double x0 = (0 - ox) / scale / unit, y0 = (0 - oy) / scale / unit;
        double x1 = (viewW - ox) / scale / unit, y1 = (viewH - oy) / scale / unit;
        return new MapRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Visible part of the native registration image when the map is displayed rotated clockwise by <paramref name="displayRotationCw"/>.</summary>
    public static MapRect VisibleRegistrationRect(double viewW, double viewH, double scale, double ox, double oy, double unit,
        int displayRotationCw, int regWidth, int regHeight)
    {
        var display = VisibleRegistrationRect(viewW, viewH, scale, ox, oy, unit);
        int rot = LocalMapRegistration.NormalizeQuarterTurn(displayRotationCw);
        if (rot == 0) return display;
        double dx0 = display.X, dy0 = display.Y, dx1 = display.Right, dy1 = display.Bottom;
        return rot switch
        {
            90 => new MapRect(dy0, regHeight - dx1, dy1 - dy0, dx1 - dx0),
            180 => new MapRect(regWidth - dx1, regHeight - dy1, dx1 - dx0, dy1 - dy0),
            270 => new MapRect(regWidth - dy1, dx0, dy1 - dy0, dx1 - dx0),
            _ => display,
        };
    }

    /// <summary>Tiles of <paramref name="level"/> that intersect the visible registration rectangle, plus a margin of tiles.</summary>
    public static TileRange VisibleTiles(MapRect visibleReg, LocalTileLevel level, int registrationWidth, int registrationHeight, int tileSize, int margin = 1)
    {
        if (registrationWidth <= 0 || registrationHeight <= 0 || tileSize <= 0 || visibleReg.Width <= 0 || visibleReg.Height <= 0) return TileRange.Empty;
        double sx = (double)level.Size / registrationWidth, sy = (double)level.Size / registrationHeight;
        double px0 = visibleReg.X * sx, py0 = visibleReg.Y * sy;
        double px1 = (visibleReg.X + visibleReg.Width) * sx, py1 = (visibleReg.Y + visibleReg.Height) * sy;
        if (px1 <= 0 || py1 <= 0 || px0 >= level.Size || py0 >= level.Size) return TileRange.Empty;
        int c0 = (int)Math.Floor(Math.Max(px0, 0) / tileSize) - margin;
        int r0 = (int)Math.Floor(Math.Max(py0, 0) / tileSize) - margin;
        int c1 = (int)Math.Floor(Math.Max(Math.Min(px1, level.Size) - 1e-9, 0) / tileSize) + margin;
        int r1 = (int)Math.Floor(Math.Max(Math.Min(py1, level.Size) - 1e-9, 0) / tileSize) + margin;
        c0 = Math.Max(0, c0); r0 = Math.Max(0, r0);
        c1 = Math.Min(level.Cols - 1, c1); r1 = Math.Min(level.Rows - 1, r1);
        return new TileRange(c0, c1, r0, r1);
    }

    /// <summary>Where a tile sits, in registration pixels.</summary>
    public static MapRect TileRegistrationRect(LocalTileLevel level, int col, int row, int registrationWidth, int registrationHeight, int tileSize)
    {
        double sx = (double)registrationWidth / level.Size, sy = (double)registrationHeight / level.Size;
        double x0 = col * tileSize, y0 = row * tileSize;
        double w = Math.Min(tileSize, level.Size - x0), h = Math.Min(tileSize, level.Size - y0);
        return new MapRect(x0 * sx, y0 * sy, w * sx, h * sy);
    }
}

/// <summary>Bounded least-recently-used cache (not thread-safe; callers lock).</summary>
public sealed class LruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map;
    private readonly LinkedList<(TKey Key, TValue Value)> _order = new();

    public LruCache(int capacity, IEqualityComparer<TKey>? comparer = null)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _map = new Dictionary<TKey, LinkedListNode<(TKey, TValue)>>(comparer);
    }

    public int Capacity => _capacity;
    public int Count => _map.Count;
    public event Action<TKey, TValue>? Evicted;

    public bool TryGet(TKey key, out TValue value)
    {
        if (_map.TryGetValue(key, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
        value = default!;
        return false;
    }

    public bool Contains(TKey key) => _map.ContainsKey(key);

    /// <summary>Adds or replaces a value. <paramref name="keep"/> protects entries from eviction (e.g. tiles on screen).</summary>
    public void Set(TKey key, TValue value, Func<TKey, bool>? keep = null)
    {
        if (_map.TryGetValue(key, out var old)) { _order.Remove(old); _map.Remove(key); }
        var node = new LinkedListNode<(TKey, TValue)>((key, value));
        _order.AddFirst(node);
        _map[key] = node;
        while (_map.Count > _capacity)
        {
            var victim = _order.Last;
            if (keep != null)
            {
                while (victim != null && keep(victim.Value.Key)) victim = victim.Previous;
                if (victim == null) break; // everything is on screen: allow temporary overflow
            }
            if (victim == null) break;
            _order.Remove(victim);
            _map.Remove(victim.Value.Key);
            Evicted?.Invoke(victim.Value.Key, victim.Value.Value);
        }
    }

    public void Clear() { _map.Clear(); _order.Clear(); }

    public IEnumerable<TKey> Keys => _order.Select(n => n.Key);
}
