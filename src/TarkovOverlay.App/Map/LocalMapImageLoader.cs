using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Local;

namespace TarkovOverlay.App.Map;

/// <summary>One decoded detail tile and where it sits, in registration pixels.</summary>
public sealed record DetailTile(BitmapSource Bitmap, MapRect RegistrationRect);

/// <summary>
/// Detail tiles of a tiled local map for the current view. MapView asks it for the tiles to draw; missing tiles are
/// decoded on a background thread and the view is redrawn when they arrive. Only tiles listed in the manifest are
/// requested, so missing (empty) tiles never touch the disk.
/// </summary>
public sealed class LocalTileSource
{
    public const int MaxCachedTiles = 64;
    private readonly record struct Key(string Layer, int Level, int Col, int Row);

    private readonly LocalTilePyramid _pyramid;
    private readonly LocalMapRegistration _reg;
    private readonly Dispatcher _ui;
    private readonly int _displayRotationCw;
    private readonly object _gate = new();
    private readonly LruCache<Key, BitmapSource> _cache = new(MaxCachedTiles);
    private readonly HashSet<Key> _pending = new();
    private readonly HashSet<Key> _failed = new();
    private HashSet<Key> _wanted = new();
    private int _generation;
    private bool _disposed;
    private readonly SurfaceTileCoverage? _coverage;
    private string _surfaceLayer = "surface";
    private string? _floorLayer;

    public LocalTileSource(LocalTilePyramid pyramid, LocalMapRegistration reg, Dispatcher ui, int displayRotationCw = 0)
    {
        _pyramid = pyramid;
        _coverage = SurfaceTileCoverage.Create(pyramid);
        _reg = reg;
        _ui = ui;
        _displayRotationCw = LocalMapRegistration.NormalizeQuarterTurn(displayRotationCw);
    }

    /// <summary>Called on the UI thread when newly decoded tiles are ready to draw.</summary>
    public event Action? TilesReady;

    public LocalTilePyramid Pyramid => _pyramid;
    public int CachedTiles { get { lock (_gate) return _cache.Count; } }

    /// <summary>Layers to draw detail for: the surface, plus the floor layer when an interior/underground floor is shown.</summary>
    public void SetLayers(string? floorLayer)
    {
        lock (_gate)
        {
            if (_floorLayer == floorLayer) return;
            _floorLayer = floorLayer;
            _generation++;
        }
    }

    public string? FloorLayer { get { lock (_gate) return _floorLayer; } }

    /// <summary>
    /// Tiles to draw for the current view (UI thread). Schedules background loads for visible tiles that are not
    /// cached yet and drops queued loads that are no longer visible.
    /// </summary>
    public void GetTiles(double viewW, double viewH, double scale, double ox, double oy,
        out LocalTileLevel? surfaceLevel, out IReadOnlyList<DetailTile> surface,
        out LocalTileLevel? floorLevel, out IReadOnlyList<DetailTile> floor)
    {
        surfaceLevel = null; floorLevel = null;
        var sList = new List<DetailTile>();
        var fList = new List<DetailTile>();
        surface = sList; floor = fList;
        double unit = _reg.Unit;
        double screenPerReg = scale * unit;
        var visible = TileViewportMath.VisibleRegistrationRect(viewW, viewH, scale, ox, oy, unit, _displayRotationCw, _reg.Width, _reg.Height);
        var wanted = new HashSet<Key>();
        var loads = new List<Key>();
        lock (_gate)
        {
            if (_disposed) return;
            Collect(_surfaceLayer, visible, screenPerReg, wanted, loads, sList, out surfaceLevel);
            if (_floorLayer is { } fl && fl != _surfaceLayer)
                Collect(fl, visible, screenPerReg, wanted, loads, fList, out floorLevel);
            _wanted = wanted;
            if (loads.Count > 0)
            {
                int gen = _generation;
                foreach (var k in loads) _pending.Add(k);
                _ = Task.Run(() => LoadBatch(loads, gen));
            }
        }
    }

    private void Collect(string layerId, MapRect visible, double screenPerReg, HashSet<Key> wanted, List<Key> loads,
        List<DetailTile> outTiles, out LocalTileLevel? level)
    {
        level = null;
        var layer = _pyramid.Layer(layerId);
        if (layer == null) return;
        level = TileViewportMath.SelectLevel(layer, screenPerReg, _pyramid.RegistrationWidth, _pyramid.OverviewWidth);
        if (level == null) return;
        var range = TileViewportMath.VisibleTiles(visible, level, _pyramid.RegistrationWidth, _pyramid.RegistrationHeight, _pyramid.TileSize);
        if (range.IsEmpty) return;
        // Centre-out order so the middle of the view sharpens first.
        // For surface tiles outside the playable border that only exist at a coarser outer level,
        // emit the covering coarser ancestor tile underneath so outer terrain/coasts stay seamless.
        var cells = new List<(int C, int R)>();
        var fallbackKeys = new HashSet<(int Level, int C, int R)>();
        var fallbacks = new List<(LocalTileLevel Lvl, int C, int R)>();
        for (int r = range.Row0; r <= range.Row1; r++)
            for (int c = range.Col0; c <= range.Col1; c++)
            {
                bool exists = level.Has(c, r);
                if (exists) cells.Add((c, r));
                if (layerId == _surfaceLayer && _coverage != null)
                {
                    if (_coverage.Fallback(level.Level, c, r) is { } fb && fallbackKeys.Add((fb.Level.Level, fb.Col, fb.Row)))
                        fallbacks.Add((fb.Level, fb.Col, fb.Row));
                    continue;
                }
                if (exists) continue;
                if (layerId == _surfaceLayer)
                {
                    for (int lv = level.Level - 1; lv >= 0; lv--)
                    {
                        var anc = layer.Levels.FirstOrDefault(l => l.Level == lv);
                        if (anc == null) continue;
                        int shift = level.Level - lv;
                        int ac = c >> shift, ar = r >> shift;
                        if (anc.Has(ac, ar))
                        {
                            if (fallbackKeys.Add((lv, ac, ar))) fallbacks.Add((anc, ac, ar));
                            break;
                        }
                    }
                }
            }
        foreach (var (anc, ac, ar) in fallbacks)
        {
            var key = new Key(layerId, anc.Level, ac, ar);
            wanted.Add(key);
            if (_cache.TryGet(key, out var bmp))
                outTiles.Add(new DetailTile(bmp, TileViewportMath.TileRegistrationRect(anc, ac, ar, _pyramid.RegistrationWidth, _pyramid.RegistrationHeight, _pyramid.TileSize)));
            else if (!_pending.Contains(key) && !_failed.Contains(key))
                loads.Add(key);
        }
        double mc = (range.Col0 + range.Col1) / 2.0, mr = (range.Row0 + range.Row1) / 2.0;
        cells.Sort((a, b) => ((a.C - mc) * (a.C - mc) + (a.R - mr) * (a.R - mr)).CompareTo((b.C - mc) * (b.C - mc) + (b.R - mr) * (b.R - mr)));
        foreach (var (c, r) in cells)
        {
            var key = new Key(layerId, level.Level, c, r);
            wanted.Add(key);
            if (_cache.TryGet(key, out var bmp))
                outTiles.Add(new DetailTile(bmp, TileViewportMath.TileRegistrationRect(level, c, r, _pyramid.RegistrationWidth, _pyramid.RegistrationHeight, _pyramid.TileSize)));
            else if (!_pending.Contains(key) && !_failed.Contains(key))
                loads.Add(key);
        }
    }

    private void LoadBatch(List<Key> loads, int gen)
    {
        bool any = false;
        foreach (var k in loads)
        {
            lock (_gate)
            {
                if (_disposed) return;
                // Stale: the view moved on or the floor changed before this tile's turn came.
                if (gen != _generation || !_wanted.Contains(k)) { _pending.Remove(k); continue; }
            }
            BitmapSource? bmp = null;
            try
            {
                bmp = LocalMapImageLoader.Load(_pyramid.TilePath(k.Layer, k.Level, k.Col, k.Row), 0);
                if (k.Layer == _surfaceLayer && _coverage != null)
                {
                    var holes = _coverage.Holes(k.Level, k.Col, k.Row);
                    if (holes.Count > 0) bmp = ClearHoles(bmp, holes, _pyramid.TileSize);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException) { }
            lock (_gate)
            {
                _pending.Remove(k);
                if (_disposed) return;
                if (bmp == null) { _failed.Add(k); continue; }
                var wantedNow = _wanted;
                _cache.Set(k, bmp, key => wantedNow.Contains(key));
                any = true;
            }
        }
        if (any && !_disposed)
            _ui.BeginInvoke(DispatcherPriority.Background, () => { if (!_disposed) TilesReady?.Invoke(); });
    }

    /// <summary>Makes baked background filler transparent so the coarse terrain or overview underneath shows through.</summary>
    internal static BitmapSource ClearHoles(BitmapSource source, IReadOnlyList<MapRect> holes, int tileSize)
    {
        int w = source.PixelWidth, h = source.PixelHeight, stride = w * 4;
        var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var pixels = new byte[stride * h];
        converted.CopyPixels(pixels, stride, 0);
        foreach (var hole in holes)
        {
            // Include one neighbouring pixel, which downsampling and JPEG compression can blend with the dark filler.
            int x0 = Math.Clamp((int)Math.Floor(hole.X * tileSize) - (hole.X > 0 ? 1 : 0), 0, w);
            int y0 = Math.Clamp((int)Math.Floor(hole.Y * tileSize) - (hole.Y > 0 ? 1 : 0), 0, h);
            int x1 = Math.Clamp((int)Math.Ceiling(hole.Right * tileSize) + (hole.Right < 1 ? 1 : 0), 0, w);
            int y1 = Math.Clamp((int)Math.Ceiling(hole.Bottom * tileSize) + (hole.Bottom < 1 ? 1 : 0), 0, h);
            if (x1 <= x0) continue;
            for (int y = y0; y < y1; y++)
                Array.Clear(pixels, y * stride + x0 * 4, (x1 - x0) * 4);
        }
        var result = BitmapSource.Create(w, h, source.DpiX, source.DpiY, PixelFormats.Pbgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _cache.Clear();
            _pending.Clear();
            _wanted = new HashSet<Key>();
        }
    }
}

/// <summary>
/// Loads locally rendered maps from the user's own folder.
/// Tiled maps (&lt;map&gt;_tiles.json): only the small overview (2048 px ≈ 16 MB) and, for a floor, its small floor
/// overview stay loaded; detail tiles are streamed by <see cref="LocalTileSource"/> for the visible area only.
/// Legacy single-PNG maps (8192 px): decoded at most <see cref="LegacyMaxDecodeWidth"/> px wide (4096 px ≈ 64 MB
/// instead of 256 MB), and only the current floor layer is kept.
/// </summary>
public sealed class LocalMapImageLoader
{
    public const int LegacyMaxDecodeWidth = 4096;
    public const int MaxFloors = 1;
    private readonly object _gate = new();
    private string? _mapDir;
    private BitmapSource? _surface;
    private readonly Dictionary<string, BitmapSource> _floors = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private LocalTileSource? _tiles;
    private int _displayRotationCw;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;

    /// <summary>Surface with <paramref name="floor"/> (null = surface only) composited at its pixel_rect.</summary>
    public MapImage Get(MapDefinition def, LocalMapLayer? floor, CancellationToken ct)
    {
        var local = def.Local ?? throw new InvalidOperationException("not a local map");
        BitmapSource surface;
        BitmapSource? overlay = null;
        LocalTileSource? tiles = null;
        bool tiled = local.Tiles != null;
        int rotCw = LocalMapRegistration.NormalizeQuarterTurn(def.LocalDisplayRotationCw);
        lock (_gate)
        {
            if (_mapDir != local.Directory || _displayRotationCw != rotCw || (tiled && _tiles == null) || (!tiled && _tiles != null))
            {
                ClearLocked();
                _mapDir = local.Directory;
                _displayRotationCw = rotCw;
                if (local.Tiles is { } pyr) _tiles = new LocalTileSource(pyr, local.Registration, _ui, rotCw);
            }
            if (tiled)
            {
                var pyr = local.Tiles!;
                surface = _surface ??= Load(pyr.OverviewFile, 0);
                if (floor is { IsSurface: false } && pyr.Layer(floor.Id) is { Overview: { } fo })
                    overlay = FloorLocked(floor.Id, pyr.PathOf(fo), ct);
                else if (floor is { IsSurface: false } && !string.IsNullOrEmpty(floor.File) && File.Exists(floor.File))
                    overlay = FloorLocked(floor.Id, floor.File, ct); // no tiled floor overview: legacy picture, capped
                tiles = _tiles;
                tiles?.SetLayers(floor is { IsSurface: false } ? floor.Id : null);
            }
            else
            {
                surface = _surface ??= Load(local.SurfaceFile, LegacyMaxDecodeWidth);
                if (floor is { IsSurface: false })
                    overlay = FloorLocked(floor.Id, floor.File, ct);
            }
        }
        ct.ThrowIfCancellationRequested();
        var reg = local.Registration;
        MapRect? place = floor is { IsSurface: false } ? reg.Place(floor.PixelRect) : null;
        var nativePlacement = reg.Place(new MapRect(0, 0, reg.Width, reg.Height));
        return new MapImage(surface, reg.DisplayPlacement(rotCw), "local", MapStyle.Satellite)
        {
            Overlay = overlay,
            OverlayPlacement = place,
            Tiles = tiles,
            Unit = reg.Unit,
            DisplayRotationCw = rotCw,
            NativePlacement = nativePlacement,
        };
    }

    private BitmapSource FloorLocked(string id, string file, CancellationToken ct)
    {
        if (_floors.TryGetValue(id, out var overlay))
        {
            _order.Remove(id); _order.Add(id);
            return overlay;
        }
        ct.ThrowIfCancellationRequested();
        overlay = Load(file, LegacyMaxDecodeWidth);
        _floors[id] = overlay;
        _order.Add(id);
        while (_order.Count > MaxFloors) { _floors.Remove(_order[0]); _order.RemoveAt(0); }
        return overlay;
    }

    public Task<MapImage> GetAsync(MapDefinition def, LocalMapLayer? floor, CancellationToken ct) =>
        Task.Run(() => Get(def, floor, ct), ct);

    /// <summary>Drops every decoded picture (map closed or local maps turned off).</summary>
    public void Clear() { lock (_gate) { ClearLocked(); _mapDir = null; } }

    private void ClearLocked()
    {
        _surface = null;
        _floors.Clear();
        _order.Clear();
        _tiles?.Dispose();
        _tiles = null;
    }

    /// <summary>Decodes a PNG or JPEG; <paramref name="maxWidth"/> &gt; 0 downsamples wider images while decoding.</summary>
    internal static BitmapSource Load(string file, int maxWidth)
    {
        // Read through a stream so the file is never left locked (the renderer may rewrite it).
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (maxWidth > 0)
        {
            var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth > maxWidth) bi.DecodePixelWidth = maxWidth;
            fs.Position = 0;
        }
        bi.StreamSource = fs;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
