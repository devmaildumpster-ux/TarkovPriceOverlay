using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace TarkovOverlay.Maps.Local;

/// <summary>
/// Absolute terrain heights from the local renderer's extraction cache (scene.json and float32 .npy arrays).
/// Only the requested samples are read; the large extraction cache is never loaded into memory as a whole.
/// </summary>
public sealed class LocalTerrain
{
    private sealed record Tile(string File, double X, double Z, double SizeX, double SizeZ, int Rows, int Cols, long Offset, bool Fortran);
    private readonly List<Tile> _tiles;
    private readonly LocalMapRegistration _reg;
    private readonly object _gate = new();
    private readonly Dictionary<(double, double), double?> _cache = new();
    private double? _median;

    private LocalTerrain(List<Tile> tiles, LocalMapRegistration reg) { _tiles = tiles; _reg = reg; }

    public static LocalTerrain? TryLoad(string dir, LocalMapRegistration reg)
    {
        try
        {
            var scene = Path.Combine(dir, "scene.json");
            if (!File.Exists(scene)) return null;
            using var doc = JsonDocument.Parse(LocalMapDiscovery.ReadJson(scene));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("map", out var m) && m.ValueKind == JsonValueKind.String &&
                LocalMapDiscovery.Canonical(m.GetString()) != LocalMapDiscovery.Canonical(reg.Map)) return null;
            if (!root.TryGetProperty("terrains", out var ts) || ts.ValueKind != JsonValueKind.Array) return null;
            var tiles = new List<Tile>();
            foreach (var t in ts.EnumerateArray())
            {
                var pos = LocalMap.Arr(t.GetProperty("pos"), 3);
                var size = LocalMap.Arr(t.GetProperty("size"), 3);
                var file = LocalMapDiscovery.ChildFile(dir, LocalMap.Str(t, "height_npy"));
                if (size[0] <= 0 || size[2] <= 0) return null;
                using var fs = Open(file);
                using var br = new BinaryReader(fs);
                var magic = br.ReadBytes(8);
                if (magic.Length != 8 || magic[0] != 0x93 || Encoding.ASCII.GetString(magic, 1, 5) != "NUMPY") return null;
                int len;
                if (magic[6] == 1) len = br.ReadUInt16();
                else if (magic[6] is 2 or 3) len = br.ReadInt32();
                else return null;
                if (len <= 0 || len > 65536) return null;
                var header = Encoding.ASCII.GetString(br.ReadBytes(len));
                if (!Regex.IsMatch(header, @"['""]descr['""]\s*:\s*['""][<|=]?f4['""]")) return null;
                var shape = Regex.Match(header, @"['""]shape['""]\s*:\s*\(\s*(\d+)\s*,\s*(\d+)\s*,?\s*\)");
                if (!shape.Success) return null;
                int rows = int.Parse(shape.Groups[1].Value, CultureInfo.InvariantCulture);
                int cols = int.Parse(shape.Groups[2].Value, CultureInfo.InvariantCulture);
                if (rows <= 0 || cols <= 0) return null;
                long offset = fs.Position;
                if (fs.Length - offset < (long)rows * cols * 4) return null;
                bool fortran = Regex.IsMatch(header, @"['""]fortran_order['""]\s*:\s*True");
                tiles.Add(new Tile(file, pos[0], pos[2], size[0], size[2], rows, cols, offset, fortran));
            }
            return tiles.Count == 0 ? null : new LocalTerrain(tiles, reg);
        }
        catch (Exception ex) when (LocalMapDiscovery.IsFileError(ex)) { return null; }
    }

    private static FileStream Open(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);

    public double? HeightAt(double x, double z)
    {
        if (!double.IsFinite(x) || !double.IsFinite(z)) return null;
        lock (_gate)
        {
            if (_cache.TryGetValue((x, z), out var cached)) return cached;
            double? result = null;
            try
            {
                result = Sample(x, z);
                if (result == null)
                {
                    _median ??= Median();
                    result = _median;
                }
            }
            catch (Exception ex) when (LocalMapDiscovery.IsFileError(ex)) { return null; }
            if (_cache.Count >= 4096) _cache.Clear();
            _cache[(x, z)] = result;
            return result;
        }
    }

    private double? Sample(double x, double z)
    {
        // The renderer writes terrain tiles in order, so a later overlapping tile wins.
        for (int i = _tiles.Count - 1; i >= 0; i--)
        {
            var t = _tiles[i];
            if (x < t.X || x > t.X + t.SizeX || z < t.Z || z > t.Z + t.SizeZ) continue;
            int col = (int)Math.Clamp((x - t.X) / t.SizeX * (t.Cols - 1), 0, t.Cols - 1);
            int row = (int)Math.Clamp((z - t.Z) / t.SizeZ * (t.Rows - 1), 0, t.Rows - 1);
            using var fs = Open(t.File);
            return Read(fs.SafeFileHandle, t, row, col);
        }
        return null;
    }

    private static double Read(SafeFileHandle h, Tile t, int row, int col)
    {
        long index = t.Fortran ? (long)col * t.Rows + row : (long)row * t.Cols + col;
        Span<byte> b = stackalloc byte[4];
        int done = 0;
        while (done < 4)
        {
            int n = RandomAccess.Read(h, b[done..], t.Offset + index * 4 + done);
            if (n == 0) throw new EndOfStreamException();
            done += n;
        }
        return BinaryPrimitives.ReadSingleLittleEndian(b);
    }

    // Outside all terrain tiles the renderer uses the median terrain height.
    private double Median()
    {
        var values = new List<double>();
        foreach (var t in _tiles)
        {
            using var fs = Open(t.File);
            int stepR = Math.Max(1, t.Rows / 64), stepC = Math.Max(1, t.Cols / 64);
            for (int r = 0; r < t.Rows; r += stepR)
                for (int c = 0; c < t.Cols; c += stepC)
                {
                    var v = Read(fs.SafeFileHandle, t, r, c);
                    if (double.IsFinite(v) && v > -9000) values.Add(v);
                }
        }
        if (values.Count == 0) return 0;
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }
}
