namespace TarkovOverlay.Maps.Local.Generator;

/// <summary>User choices for one generator run.</summary>
public sealed class MapGeneratorOptions
{
    /// <summary>Path to EscapeFromTarkov_Data.</summary>
    public string EftDataFolder { get; set; } = "";
    /// <summary>Folder that receives one sub-folder per map.</summary>
    public string OutputFolder { get; set; } = "";
    /// <summary>Where each map's temporary 3D extraction cache goes. Empty = &lt;OutputFolder&gt;\cache.</summary>
    public string? CacheFolder { get; set; }
    /// <summary>Folder with the bundled generator scripts (extract_map.py, render_map.py, requirements.txt, borders).</summary>
    public string ToolsFolder { get; set; } = "";
    /// <summary>Map ids to generate, in catalog order.</summary>
    public List<string> Maps { get; set; } = new();
    public MapGeneratorQuality Quality { get; set; } = MapGeneratorQuality.High;
    public int Msaa { get; set; } = 4;
    public double Anisotropy { get; set; } = 8;
    /// <summary>Max albedo texture size kept in the cache (HQ pipeline uses 2048).</summary>
    public int TextureMax { get; set; } = 2048;
    public int TerrainResolution { get; set; } = 4096;
    public int TileSize { get; set; } = 512;
    /// <summary>Delete each map's extraction cache once that map has rendered (saves about 10 GB).</summary>
    public bool CleanCacheAfterEachMap { get; set; } = true;
    /// <summary>Reuse an existing extraction cache (scene.json) instead of extracting again.</summary>
    public bool ReuseExistingCache { get; set; } = true;

    public string EffectiveCacheFolder =>
        string.IsNullOrWhiteSpace(CacheFolder) ? Path.Combine(OutputFolder, "cache") : CacheFolder!;
    /// <summary>Private Python environment, kept on the output drive.</summary>
    public string VenvFolder => Path.Combine(OutputFolder, ".mapgen-venv");
    /// <summary>Temporary files and pip downloads, removed after each run.</summary>
    public string TempFolder => Path.Combine(OutputFolder, "_tmp");
    /// <summary>Where the bundled Windows Python runtime is unpacked. Null = %LOCALAPPDATA%\TarkovPriceOverlay\mapgen-runtime.</summary>
    public string? RuntimeRootFolder { get; set; }
    public string EffectiveRuntimeRootFolder =>
        string.IsNullOrWhiteSpace(RuntimeRootFolder) ? MapGeneratorRuntime.DefaultRootFolder() : RuntimeRootFolder!;
    /// <summary>Optional runtime spec override (tests).</summary>
    internal MapGeneratorRuntimeSpec? RuntimeSpec { get; set; }
    /// <summary>Optional HTTP handler override for runtime download (tests).</summary>
    internal HttpMessageHandler? RuntimeHttpHandler { get; set; }
    /// <summary>Optional allowed test origin for runtime download (tests).</summary>
    internal Uri? RuntimeTestOrigin { get; set; }
    /// <summary>Optional import-check override (tests).</summary>
    internal Func<string, bool, CancellationToken, Task<bool>>? ImportChecker { get; set; }
}

/// <summary>A process to start: executable plus argument list (never a shell command line).</summary>
public sealed record MapGeneratorCommand(string FileName, IReadOnlyList<string> Arguments)
{
    public override string ToString() => FileName + " " + string.Join(" ", Arguments.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
}

/// <summary>Builds the extract_map.py / render_map.py command lines for the HQ pipeline.</summary>
public static class MapGeneratorCommandBuilder
{
    public static string ExtractScript(MapGeneratorOptions o) => Path.Combine(o.ToolsFolder, "extract_map.py");
    public static string RenderScript(MapGeneratorOptions o) => Path.Combine(o.ToolsFolder, "render_map.py");
    public static string RequirementsFile(MapGeneratorOptions o) => Path.Combine(o.ToolsFolder, "requirements.txt");
    public static string CacheDir(MapGeneratorOptions o, string map) => Path.Combine(o.EffectiveCacheFolder, map);
    public static string MapOutputDir(MapGeneratorOptions o, string map) => Path.Combine(o.OutputFolder, map);
    public static string BorderFile(MapGeneratorOptions o, string map) => Path.Combine(o.ToolsFolder, "borders", map + ".json");

    public static MapGeneratorCommand Extract(string python, MapGeneratorOptions o, string map, bool isolated = false)
    {
        var args = new List<string>();
        if (isolated) args.Add("-I");
        args.AddRange(new[]
        {
            "-u", ExtractScript(o),
            "--eft-data", o.EftDataFolder,
            "--map", map,
            "--out", CacheDir(o, map),
            "--tex-max", o.TextureMax.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--terrain-res", o.TerrainResolution.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        return new MapGeneratorCommand(python, args);
    }

    public static MapGeneratorCommand Render(string python, MapGeneratorOptions o, string map, bool isolated = false)
    {
        var info = MapGeneratorCatalog.Find(map) ?? throw new ArgumentException($"Unknown map '{map}'.", nameof(map));
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var ppm = info.DetailPixelsPerMetre(o.Quality);
        var args = new List<string>();
        if (isolated) args.Add("-I");
        args.AddRange(new[]
        {
            "-u", RenderScript(o),
            "--cache", CacheDir(o, map),
            "--out", MapOutputDir(o, map),
            "--prefix", map + "_topdown",
            "--layers", "auto",
            "--tiles",
            "--tile-size", o.TileSize.ToString(inv),
            "--detail-ppm", ppm.ToString("0.##", inv),
            "--msaa", o.Msaa.ToString(inv),
            "--anisotropy", o.Anisotropy.ToString("0.##", inv),
        });
        // Big outdoor maps: lighter outdoor surface, while every interior/underground floor keeps --detail-ppm.
        if (info.SurfacePixelsPerMetre(o.Quality) is double surfacePpm && surfacePpm < ppm)
            args.AddRange(new[] { "--surface-ppm", surfacePpm.ToString("0.##", inv) });
        var border = BorderFile(o, info.Id);
        if (info.UseBorderCull && File.Exists(border)) args.AddRange(new[] { "--borders", border });
        else args.Add("--no-border-cull");
        return new MapGeneratorCommand(python, args);
    }

    /// <summary>Selected ids normalized to catalog ids, de-duplicated, in catalog order.</summary>
    public static IReadOnlyList<string> NormalizeSelection(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
            if (MapGeneratorCatalog.Find(id) is { } m) set.Add(m.Id);
        return MapGeneratorCatalog.Maps.Where(m => set.Contains(m.Id)).Select(m => m.Id).ToList();
    }
}
