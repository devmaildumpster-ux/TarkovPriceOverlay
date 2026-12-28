using System.Windows.Media.Imaging;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Local;

namespace TarkovOverlay.App.Map;

/// <summary>
/// Loads locally rendered map pictures (8192 px surface + cropped transparent floor layers) from the user's own
/// folder. Only the current map is kept in memory: its surface plus the floor layers decoded so far (at most
/// <see cref="MaxFloors"/>), so switching floors back and forth is instant and switching maps frees the old pictures.
/// </summary>
public sealed class LocalMapImageLoader
{
    public const int MaxFloors = 3;
    private readonly object _gate = new();
    private string? _mapDir;
    private BitmapSource? _surface;
    private readonly Dictionary<string, BitmapSource> _floors = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();

    /// <summary>Surface with <paramref name="floor"/> (null = surface only) composited at its pixel_rect.</summary>
    public MapImage Get(MapDefinition def, LocalMapLayer? floor, CancellationToken ct)
    {
        var local = def.Local ?? throw new InvalidOperationException("not a local map");
        BitmapSource surface;
        BitmapSource? overlay = null;
        lock (_gate)
        {
            if (_mapDir != local.Directory) { ClearLocked(); _mapDir = local.Directory; }
            surface = _surface ??= Load(local.SurfaceFile);
            if (floor is { IsSurface: false })
            {
                if (!_floors.TryGetValue(floor.Id, out overlay))
                {
                    ct.ThrowIfCancellationRequested();
                    overlay = Load(floor.File);
                    _floors[floor.Id] = overlay;
                    _order.Add(floor.Id);
                    while (_order.Count > MaxFloors) { _floors.Remove(_order[0]); _order.RemoveAt(0); }
                }
                else { _order.Remove(floor.Id); _order.Add(floor.Id); }
            }
        }
        ct.ThrowIfCancellationRequested();
        var reg = local.Registration;
        MapRect? place = floor is { IsSurface: false } ? reg.Place(floor.PixelRect) : null;
        return new MapImage(surface, reg.Place(new MapRect(0, 0, reg.Width, reg.Height)), "local", MapStyle.Satellite)
        {
            Overlay = overlay,
            OverlayPlacement = place,
        };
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
    }

    private static BitmapSource Load(string file)
    {
        // Read through a stream so the file is never left locked (the renderer may rewrite it).
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.StreamSource = fs;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
