using System.Buffers.Binary;
using System.Text.Json;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Settings;

namespace TarkovOverlay.Maps.Local;

public static class LocalMapDiscovery
{
    public static readonly IReadOnlyList<string> Maps = new[]
    {
        "woods", "factory", "labs", "groundzero", "customs", "interchange", "reserve", "shoreline", "lighthouse", "endoftheline", "streets",
        "terminal", "icebreaker", "the-labyrinth"
    };

    public static string? Canonical(string? name)
    {
        var n = new string((name ?? "").Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return n switch
        {
            "woods" => "woods",
            "factory" or "factoryday" or "factory4day" or "factory4night" or "nightfactory" or "infectedfactory" => "factory",
            "labs" or "lab" or "thelab" or "laboratory" or "thelabdark" or "infectedlab" or "laboratorydark" => "labs",
            "groundzero" or "groundzero21" or "groundzerotutorial" or "sandbox" or "sandboxhigh" => "groundzero",
            "customs" => "customs",
            "interchange" => "interchange",
            "reserve" => "reserve",
            "shoreline" => "shoreline",
            "lighthouse" => "lighthouse",
            "endoftheline" or "endofline" => "endoftheline",
            "streets" or "streetsoftarkov" => "streets",
            "terminal" => "terminal",
            "icebreaker" => "icebreaker",
            // Folder / file prefix is the overlay key "the-labyrinth" (scene.json stores the --map id used to generate it).
            "thelabyrinth" or "labyrinth" => "the-labyrinth",
            _ => null,
        };
    }

    public static string OverlayKey(string map) => (Canonical(map) ?? map) switch
    {
        "labs" => "the-lab",
        "groundzero" => "ground-zero",
        "endoftheline" => "end-of-the-line",
        "streets" => "streets-of-tarkov",
        var m => m,
    };

    /// <summary>True for fully indoor maps whose unclipped top-down surface pass is a roof.</summary>
    public static bool IsIndoorMap(string? map) => Canonical(map) is "factory" or "labs" or "the-labyrinth";

    /// <summary>
    /// Upper bound on playable floor slice starts (world Y in metres) for indoor maps.
    /// Slices starting at or above this height are roof trusses, roof slabs, or skylights.
    /// </summary>
    public static double? IndoorMaxPlayableFloorY(string? map) => Canonical(map) switch
    {
        "factory" => 9.5,
        "labs" => 6.5,
        "the-labyrinth" => 6.5,
        _ => null,
    };

    /// <summary>Picks the main ground-floor layer from playable indoor floors (existing manifests where Surface is the roof).</summary>
    internal static LocalMapLayer SelectMainGroundFloor(IReadOnlyList<LocalMapLayer> playable)
    {
        static double Score(LocalMapLayer l) =>
            l.CoveragePct ?? (l.PixelRect.Width * l.PixelRect.Height);

        // Prefer a floor containing typical ground-floor spawn height (0.5 m, then 0.0 m).
        var atHalf = playable.Where(l => l.PlayerYMin <= 0.5 && l.PlayerYMax > 0.5).OrderByDescending(Score).FirstOrDefault();
        if (atHalf != null) return atHalf;
        var atZero = playable.Where(l => l.PlayerYMin <= 0.0 && l.PlayerYMax > 0.0).OrderByDescending(Score).FirstOrDefault();
        if (atZero != null) return atZero;
        var low = playable.Where(l => l.PlayerYMin <= 2.0).OrderByDescending(Score).FirstOrDefault();
        return low ?? playable.OrderByDescending(Score).First();
    }

    public static IReadOnlyList<string> DefaultRoots()
    {
        var list = new List<string>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(home)) list.Add(Path.Combine(home, "tarkov-mapgen-runner", "local-runner", "out"));
        if (!string.IsNullOrEmpty(local)) list.Add(Path.Combine(local, "TarkovPriceOverlay", "local-maps"));
        return list;
    }

    public static string NormalizePath(string path)
    {
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim());
        return Path.GetFullPath(p);
    }

    public static IReadOnlyList<string> Roots(string? configured, IReadOnlyList<string>? defaults = null)
    {
        if (string.IsNullOrWhiteSpace(configured)) return defaults ?? DefaultRoots();
        try { return new[] { NormalizePath(configured) }; }
        catch (Exception ex) when (IsFileError(ex)) { return Array.Empty<string>(); }
    }

    /// <summary>Maps available under the configured or automatically detected folders.</summary>
    public static (string? Root, IReadOnlyList<string> Maps) Detect(string? configured, IReadOnlyList<string>? defaults = null)
    {
        string? first = null;
        var found = new List<string>();
        foreach (var root in Roots(configured, defaults))
        {
            foreach (var m in Maps)
            {
                if (!Directories(root, m).Any(d => File.Exists(Path.Combine(d, $"{m}_topdown_8192_registration.json")) && (File.Exists(Path.Combine(d, $"{m}_topdown_8192.png")) || File.Exists(Path.Combine(d, $"{m}_topdown_8192.jpg")) || File.Exists(Path.Combine(d, $"{m}_tiles.json"))))) continue;
                first ??= root;
                if (!found.Contains(m)) found.Add(m);
            }
        }
        return (first, found);
    }

    public static MapDefinition? Resolve(MapSettings settings, MapDefinition? standard, string requestedName, IReadOnlyList<string>? defaults = null)
    {
        if (!settings.PreferLocalMaps) return standard;
        var local = Find(settings.LocalMapsPath, standard, requestedName, defaults);
        return local == null ? standard : local.CreateDefinition(standard, requestedName);
    }

    public static LocalMap? Find(string? configured, MapDefinition? standard, string requestedName, IReadOnlyList<string>? defaults = null)
    {
        var map = standard != null ? Canonical(standard.Key) ?? Canonical(standard.GroupName) : Canonical(requestedName);
        if (map == null && standard != null) map = Canonical(requestedName);
        if (map == null) return null;
        var defaultRoots = defaults ?? DefaultRoots();
        foreach (var root in Roots(configured, defaultRoots))
            foreach (var dir in Directories(root, map))
            {
                var found = TryLoad(dir, map, root, defaultRoots);
                if (found != null) return found;
            }
        return null;
    }

    private static IEnumerable<string> Directories(string root, string map)
    {
        yield return Path.Combine(root, map);
        yield return root;
        yield return Path.Combine(root, "out", map);
        yield return Path.Combine(root, "local-runner", "out", map);
    }

    public static LocalMap? TryLoad(string dir, string map, string? root = null, IReadOnlyList<string>? defaults = null)
    {
        try
        {
            var regFile = Path.Combine(dir, $"{map}_topdown_8192_registration.json");
            if (!File.Exists(regFile)) return null;
            var reg = LocalMapRegistration.Parse(ReadJson(regFile));
            if (Canonical(reg.Map) != map) return null;
            var tiles = LocalTilePyramid.TryLoad(dir, map, reg);
            var surfaceFile = Path.Combine(dir, $"{map}_topdown_8192.png");
            var jpegFile = Path.Combine(dir, $"{map}_topdown_8192.jpg");
            bool hasPng = File.Exists(surfaceFile), hasJpeg = File.Exists(jpegFile);
            (int W, int H)? size = hasPng ? PngSize(surfaceFile) : null;
            if ((size == null || size.Value.W != reg.Width || size.Value.H != reg.Height) && hasJpeg)
            {
                surfaceFile = jpegFile;
                size = JpegSize(jpegFile);
            }
            bool hasLegacySurface = size != null && size.Value.W == reg.Width && size.Value.H == reg.Height;
            if (!hasLegacySurface)
            {
                if (tiles == null) return null;
                surfaceFile = tiles.OverviewFile;
            }

            var surface = new LocalMapLayer("surface", "Surface", surfaceFile, LocalLayerMode.Surface,
                new MapRect(0, 0, reg.Width, reg.Height), -999, 999, Array.Empty<LocalFootprint>());
            var layers = new List<LocalMapLayer> { surface };
            string? warning = null;
            int renderVersion = tiles?.RenderVersion ?? 0;
            bool surfaceIsGround = false;
            var layersFile = Path.Combine(dir, $"{map}_topdown_layers.json");
            if (File.Exists(layersFile))
            {
                try
                {
                    using var doc = JsonDocument.Parse(ReadJson(layersFile));
                    var d = doc.RootElement;
                    if (d.TryGetProperty("render_version", out var rv) && rv.ValueKind == JsonValueKind.Number && rv.TryGetInt32(out var rvi))
                        renderVersion = Math.Max(renderVersion, rvi);
                    if (d.TryGetProperty("surface_is_ground", out var sig) && sig.ValueKind == JsonValueKind.True)
                        surfaceIsGround = true;
                    if (Canonical(LocalMap.Str(d, "map")) != map || LocalMap.Int(d, "width") != reg.Width || LocalMap.Int(d, "height") != reg.Height)
                        throw new FormatException("floor layers do not match the surface");
                    var b = LocalMap.Obj(d, "world_bounds");
                    if (Math.Abs(LocalMap.Num(b, "min_x") - reg.MinX) > 0.01 || Math.Abs(LocalMap.Num(b, "max_x") - reg.MaxX) > 0.01 ||
                        Math.Abs(LocalMap.Num(b, "min_z") - reg.MinZ) > 0.01 || Math.Abs(LocalMap.Num(b, "max_z") - reg.MaxZ) > 0.01)
                        throw new FormatException("floor layers have different bounds");
                    if (!d.TryGetProperty("layers", out var arr) || arr.ValueKind != JsonValueKind.Array) throw new FormatException("missing floor layers");
                    foreach (var e in arr.EnumerateArray())
                    {
                        try
                        {
                            var id = LocalMap.Str(e, "id");
                            var modeName = LocalMap.Str(e, "mode");
                            if (modeName == "surface" || id == "surface") continue;
                            if (id == "auto" || layers.Any(l => l.Id == id)) continue;
                            LocalLayerMode mode = modeName switch
                            {
                                "terrain_rel" => LocalLayerMode.TerrainRelative,
                                "abs_y" => LocalLayerMode.Absolute,
                                _ => throw new FormatException("unknown floor mode"),
                            };
                            string? file = null;
                            if (e.TryGetProperty("file", out var fe) && fe.ValueKind == JsonValueKind.String && fe.GetString() is { Length: > 0 } rawFile)
                            {
                                try
                                {
                                    var candidate = ChildFile(dir, rawFile);
                                    if (PngSize(candidate) != null) file = candidate;
                                }
                                catch (FormatException) { }
                            }
                            if (file == null && tiles?.Layer(id) is { } tileLayer)
                            {
                                if (tileLayer.Overview is { } ovRel)
                                    file = tiles.PathOf(ovRel);
                                else if (tileLayer.Levels.Any(lv => lv.Tiles.Count > 0))
                                    file = "";
                            }
                            if (file == null) throw new FormatException("missing floor image");
                            var rect = LocalMap.Arr(e.GetProperty("pixel_rect"), 4);
                            if (rect[0] < 0 || rect[1] < 0 || rect[2] <= 0 || rect[3] <= 0 ||
                                rect[0] + rect[2] > reg.Width + 2 || rect[1] + rect[3] > reg.Height + 2)
                                throw new FormatException("floor is outside the surface");
                            double lo = LocalMap.Num(e, "player_y_min"), hi = LocalMap.Num(e, "player_y_max");
                            if (hi <= lo) throw new FormatException("invalid floor heights");
                            var fps = new List<LocalFootprint>();
                            if (e.TryGetProperty("footprints", out var fa) && fa.ValueKind == JsonValueKind.Array)
                                foreach (var f in fa.EnumerateArray())
                                {
                                    var a = LocalMap.Arr(f, 4);
                                    fps.Add(new LocalFootprint(Math.Min(a[0], a[2]), Math.Min(a[1], a[3]), Math.Max(a[0], a[2]), Math.Max(a[1], a[3])));
                                }
                            var name = e.TryGetProperty("name", out var ne) && ne.ValueKind == JsonValueKind.String ? ne.GetString() ?? id : id;
                            var layer = new LocalMapLayer(id, name, file, mode, new MapRect(rect[0], rect[1], rect[2], rect[3]), lo, hi, fps)
                            {
                                ClipYMin = Optional(e, "clip_y_min"),
                                ClipYMax = Optional(e, "clip_y_max"),
                                CoveragePct = Optional(e, "coverage_pct"),
                            };
                            if (layers.Any(l => l.Label == layer.Label)) layer = layer with { Name = name };
                            layers.Add(layer);
                        }
                        catch (Exception ex) when (IsFileError(ex)) { warning = "Some local floor layers are missing or invalid."; }
                    }
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    layers.RemoveRange(1, layers.Count - 1);
                    warning = "Local floor layers could not be read; showing the surface.";
                }
            }

            LocalTerrain? terrain = null;
            if (layers.Any(l => l.Mode == LocalLayerMode.TerrainRelative))
            {
                foreach (var c in TerrainCandidates(dir, map, root, defaults ?? DefaultRoots()))
                {
                    terrain = LocalTerrain.TryLoad(c, reg);
                    if (terrain != null) break;
                }
                if (terrain == null) warning = "Terrain heights were not found: automatic floors show the surface. Manual floor selection still works.";
            }
            bool isIndoor = IsIndoorMap(map);
            LocalMapLayer? defaultLayer = null;
            if (isIndoor)
            {
                if (IndoorMaxPlayableFloorY(map) is { } maxY)
                {
                    var playable = layers.Where(l => !l.IsSurface && l.Mode == LocalLayerMode.Absolute && (l.ClipYMin ?? l.PlayerYMin) < maxY).ToList();
                    if (playable.Count > 0)
                        layers.RemoveAll(l => !l.IsSurface && l.Mode == LocalLayerMode.Absolute && (l.ClipYMin ?? l.PlayerYMin) >= maxY);
                }
                var remainingIndoor = layers.Where(l => !l.IsSurface && l.Mode == LocalLayerMode.Absolute).ToList();
                if (!surfaceIsGround && remainingIndoor.Count > 0)
                    defaultLayer = SelectMainGroundFloor(remainingIndoor);
            }
            return new LocalMap
            {
                Registration = reg,
                Directory = Path.GetFullPath(dir),
                SurfaceFile = surfaceFile,
                Surface = surface,
                Layers = layers,
                Terrain = terrain,
                Warning = warning,
                Tiles = tiles,
                IsIndoor = isIndoor,
                SurfaceIsGround = surfaceIsGround || !isIndoor,
                RenderVersion = renderVersion,
                DefaultLayer = defaultLayer,
            };
        }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
    }

    private static IEnumerable<string> TerrainCandidates(string dir, string map, string? root, IReadOnlyList<string> defaults)
    {
        var full = Path.GetFullPath(dir);
        yield return Path.Combine(full, "terrain");
        yield return full;
        yield return Path.Combine(full, "cache");
        yield return Path.Combine(full, "cache", map);
        var parent = Path.GetDirectoryName(full);
        if (parent != null)
        {
            yield return Path.Combine(parent, "cache", map);
            var grand = Path.GetDirectoryName(parent);
            if (grand != null) yield return Path.Combine(grand, "cache", map);
        }
        if (root != null)
        {
            var rp = Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (rp != null) yield return Path.Combine(rp, "cache", map);
        }
        foreach (var d in defaults)
        {
            var p = Path.GetDirectoryName(Path.GetFullPath(d));
            if (p != null) yield return Path.Combine(p, "cache", map);
        }
    }

    internal static string ChildFile(string dir, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || Path.IsPathRooted(name))
            throw new FormatException("local map file must be in the map folder");
        return Path.Combine(dir, name);
    }

    public static (int W, int H)? PngSize(string file)
    {
        if (!File.Exists(file)) return null;
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> h = stackalloc byte[24];
        if (fs.ReadAtLeast(h, 24, throwOnEndOfStream: false) < 24) return null;
        ReadOnlySpan<byte> sig = stackalloc byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        if (!h[..8].SequenceEqual(sig) || h[12] != 'I' || h[13] != 'H' || h[14] != 'D' || h[15] != 'R') return null;
        int w = BinaryPrimitives.ReadInt32BigEndian(h[16..20]), ht = BinaryPrimitives.ReadInt32BigEndian(h[20..24]);
        if (w <= 0 || ht <= 0 || w > 16384 || ht > 16384 || (long)w * ht > 8192L * 8192L) return null;
        return (w, ht);
    }

    public static (int W, int H)? JpegSize(string file)
    {
        if (!File.Exists(file)) return null;
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.ReadByte() != 0xFF || fs.ReadByte() != 0xD8) return null;
        Span<byte> b = stackalloc byte[5];
        while (fs.Position < fs.Length)
        {
            if (fs.ReadByte() != 0xFF) return null;
            int marker;
            do { marker = fs.ReadByte(); } while (marker == 0xFF);
            if (marker < 0 || marker == 0x00 || marker == 0xD9 || marker == 0xDA || marker == 0xD8) return null;
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (fs.ReadAtLeast(b[..2], 2, throwOnEndOfStream: false) < 2) return null;
            int length = BinaryPrimitives.ReadUInt16BigEndian(b[..2]);
            if (length < 2 || fs.Position + length - 2 > fs.Length) return null;
            // Start-of-frame markers: baseline, extended and progressive JPEG (not DHT, JPG or DAC).
            if (marker >= 0xC0 && marker <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
            {
                if (length < 8) return null;
                if (fs.ReadAtLeast(b, 5, throwOnEndOfStream: false) < 5) return null;
                int ht = BinaryPrimitives.ReadUInt16BigEndian(b[1..3]), w = BinaryPrimitives.ReadUInt16BigEndian(b[3..5]);
                if (w <= 0 || ht <= 0 || w > 16384 || ht > 16384 || (long)w * ht > 8192L * 8192L) return null;
                return (w, ht);
            }
            fs.Seek(length - 2, SeekOrigin.Current);
        }
        return null;
    }

    internal static string ReadJson(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > 64L * 1024 * 1024) throw new FormatException("local map metadata is too large");
        using var sr = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
        return sr.ReadToEnd();
    }

    private static double? Optional(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    internal static bool IsFileError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
        or FormatException or ArgumentException or NotSupportedException or InvalidOperationException or KeyNotFoundException
        or OverflowException or System.Security.SecurityException;
}
