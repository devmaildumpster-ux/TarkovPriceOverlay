namespace TarkovOverlay.Maps.Local.Generator;

/// <summary>Detail level of the generated tile pyramid.</summary>
public enum MapGeneratorQuality
{
    /// <summary>50 px/m interior/underground floors on every map; big outdoor surfaces 25 px/m, small maps 50 px/m.</summary>
    High,
    /// <summary>32 / 24 / 16 px/m for small / medium / large maps.</summary>
    Balanced,
    /// <summary>16 px/m for every map.</summary>
    Fast,
}

/// <summary>Size class of a map, which picks its pixels-per-metre tier.</summary>
public enum MapSizeClass { Small, Medium, Large }

/// <summary>What is already in the output folder for a map.</summary>
public enum MapGenerationStatus
{
    NotGenerated,
    /// <summary>An older single-image 8192 px render without detail tiles.</summary>
    Legacy8K,
    /// <summary>A tiled detail pyramid (&lt;map&gt;_tiles.json).</summary>
    ReadyTiled,
}

/// <summary>One map the local generator can build.</summary>
public sealed record MapGeneratorMap(string Id, string DisplayName, MapSizeClass Size, bool HasBorderFile, bool UseBorderCull)
{
    /// <summary>Per-map detail overrides (High, Balanced, Fast) for maps that need more than their size class, e.g. The Labyrinth.</summary>
    public (double High, double Balanced, double Fast)? DetailOverride { get; init; }

    public double DetailPixelsPerMetre(MapGeneratorQuality quality) => DetailOverride is { } o
        ? quality switch { MapGeneratorQuality.Fast => o.Fast, MapGeneratorQuality.Balanced => o.Balanced, _ => o.High }
        : MapGeneratorCatalog.DetailPixelsPerMetre(Size, quality);
    /// <summary>Outdoor surface detail when it is lower than <see cref="DetailPixelsPerMetre"/>; null = same as the floors.</summary>
    public double? SurfacePixelsPerMetre(MapGeneratorQuality quality) => MapGeneratorCatalog.SurfacePixelsPerMetre(Size, quality);
}

/// <summary>The maps supported by the local HD map generator, with their default detail tiers.</summary>
public static class MapGeneratorCatalog
{
    public static readonly IReadOnlyList<MapGeneratorMap> Maps = new[]
    {
        new MapGeneratorMap("labs", "Labs", MapSizeClass.Small, true, false),
        new MapGeneratorMap("factory", "Factory", MapSizeClass.Small, true, true),
        new MapGeneratorMap("groundzero", "Ground Zero", MapSizeClass.Small, true, true),
        new MapGeneratorMap("customs", "Customs", MapSizeClass.Medium, true, true),
        new MapGeneratorMap("reserve", "Reserve", MapSizeClass.Medium, true, true),
        new MapGeneratorMap("interchange", "Interchange", MapSizeClass.Medium, true, true),
        new MapGeneratorMap("streets", "Streets of Tarkov", MapSizeClass.Medium, true, true),
        new MapGeneratorMap("endoftheline", "End of the Line", MapSizeClass.Medium, false, false),
        new MapGeneratorMap("shoreline", "Shoreline", MapSizeClass.Large, true, true),
        new MapGeneratorMap("lighthouse", "Lighthouse", MapSizeClass.Large, true, true),
        new MapGeneratorMap("woods", "Woods", MapSizeClass.Large, true, true),
        new MapGeneratorMap("terminal", "Terminal", MapSizeClass.Large, false, false),
        new MapGeneratorMap("icebreaker", "Icebreaker", MapSizeClass.Small, false, false),
        // Tiny indoor maze: extra sharp so trap locations stay readable (80 / 50 / 32 px/m).
        new MapGeneratorMap("the-labyrinth", "The Labyrinth", MapSizeClass.Small, false, false) { DetailOverride = (80, 50, 32) },
    };

    public static MapGeneratorMap? Find(string? id)
    {
        var c = LocalMapDiscovery.Canonical(id);
        return c == null ? null : Maps.FirstOrDefault(m => m.Id == c);
    }

    public static double DetailPixelsPerMetre(MapSizeClass size, MapGeneratorQuality quality) => quality switch
    {
        MapGeneratorQuality.Fast => 16,
        MapGeneratorQuality.Balanced => size switch { MapSizeClass.Small => 32, MapSizeClass.Medium => 24, _ => 16 },
        // High: every interior/underground floor at 50 px/m; big outdoor surfaces are lowered separately (--surface-ppm).
        _ => 50,
    };

    /// <summary>Outdoor surface px/m cap, or null when the surface uses the same detail as the floor layers.</summary>
    public static double? SurfacePixelsPerMetre(MapSizeClass size, MapGeneratorQuality quality) =>
        quality == MapGeneratorQuality.High && size != MapSizeClass.Small ? 25 : null;

    public static string QualityLabel(MapGeneratorQuality quality) => quality switch
    {
        MapGeneratorQuality.Balanced => "Balanced (32 / 24 / 16 px/m)",
        MapGeneratorQuality.Fast => "Fast (16 px/m)",
        _ => "High (50 px/m interiors, 25 px/m big outdoor surfaces)",
    };

    /// <summary>Folders that may hold a map's output: &lt;root&gt;/&lt;map&gt;, &lt;root&gt; itself, or the runner layouts.</summary>
    public static IEnumerable<string> MapDirectories(string root, string map)
    {
        yield return Path.Combine(root, map);
        yield return root;
        yield return Path.Combine(root, "out", map);
        yield return Path.Combine(root, "local-runner", "out", map);
    }

    /// <summary>Checks the output folder for a tiled pyramid, an older 8192 px render, or nothing.</summary>
    public static MapGenerationStatus Status(string? outputRoot, string map)
    {
        if (string.IsNullOrWhiteSpace(outputRoot)) return MapGenerationStatus.NotGenerated;
        string root;
        try { root = LocalMapDiscovery.NormalizePath(outputRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return MapGenerationStatus.NotGenerated; }
        var legacy = false;
        try
        {
            foreach (var dir in MapDirectories(root, map))
            {
                if (File.Exists(Path.Combine(dir, $"{map}_tiles.json"))) return MapGenerationStatus.ReadyTiled;
                if (File.Exists(Path.Combine(dir, $"{map}_topdown_8192_registration.json"))) legacy = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return legacy ? MapGenerationStatus.Legacy8K : MapGenerationStatus.NotGenerated;
    }

    public static string StatusLabel(MapGenerationStatus status) => status switch
    {
        MapGenerationStatus.ReadyTiled => "Ready (tiled)",
        MapGenerationStatus.Legacy8K => "Legacy 8K",
        _ => "Not generated",
    };

    /// <summary>Current render_map.py manifest render_version (6: Factory basement fake-room shells blacked out; 5: Ground Zero roads/underground, Interchange absolute floor slicing + OLI/IDEA shells, universal clear cut walls on all interior layers).</summary>
    public const int CurrentRenderVersion = 6;

    /// <summary>
    /// Reads render_version from a generated map's manifest (0 for older renders without the field, null if not generated).
    /// </summary>
    public static int? RenderVersion(string? outputRoot, string map)
    {
        if (string.IsNullOrWhiteSpace(outputRoot)) return null;
        string root;
        try { root = LocalMapDiscovery.NormalizePath(outputRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        int? best = null;
        try
        {
            foreach (var dir in MapDirectories(root, map))
            {
                var tilesFile = Path.Combine(dir, $"{map}_tiles.json");
                var layersFile = Path.Combine(dir, $"{map}_topdown_layers.json");
                var regFile = Path.Combine(dir, $"{map}_topdown_8192_registration.json");
                if (!File.Exists(tilesFile) && !File.Exists(regFile)) continue;
                int ver = 0;
                foreach (var f in new[] { tilesFile, layersFile })
                {
                    if (!File.Exists(f)) continue;
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(LocalMapDiscovery.ReadJson(f));
                        if (doc.RootElement.TryGetProperty("render_version", out var rv) &&
                            rv.ValueKind == System.Text.Json.JsonValueKind.Number && rv.TryGetInt32(out var v))
                            ver = Math.Max(ver, v);
                    }
                    catch (Exception ex) when (LocalMapDiscovery.IsFileError(ex)) { }
                }
                best = best == null ? ver : Math.Max(best.Value, ver);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return best;
    }

    /// <summary>
    /// True when an existing generated map (indoor or outdoor) was built by an older generator version and has visual
    /// improvements that only re-generating can apply.
    /// </summary>
    public static bool NeedsRegenerateHint(string? outputRoot, string map) =>
        RenderVersion(outputRoot, map) is int v && v < CurrentRenderVersion;

    public sealed record OutputDrive(string Root, long FreeSpace);

    /// <summary>
    /// Default output folder: the configured local maps folder, else TarkovPriceOverlay-Maps on the drive
    /// where Escape from Tarkov is installed, else on the fixed drive with the most free space.
    /// </summary>
    public static string DefaultOutputFolder(string? configured, string? eftData)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        var drives = new List<OutputDrive>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType == DriveType.Fixed && d.IsReady) drives.Add(new OutputDrive(d.RootDirectory.FullName, d.AvailableFreeSpace));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return ChooseOutputFolder(configured, eftData, drives);
    }

    public static string ChooseOutputFolder(string? configured, string? eftData, IEnumerable<OutputDrive> fixedDrives)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        if (!string.IsNullOrWhiteSpace(eftData))
        {
            try
            {
                var p = Environment.ExpandEnvironmentVariables(eftData.Trim().Trim('"'));
                if (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/'))
                    return InDriveRoot(char.ToUpperInvariant(p[0]) + @":\");
                if (p.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    var parts = p.Substring(2).Split('\\');
                    if (parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0)
                        return InDriveRoot(@"\\" + parts[0] + "\\" + parts[1] + "\\");
                }
                if (Path.IsPathRooted(p) && Path.GetPathRoot(p) is { Length: > 0 } r)
                    return InDriveRoot(r);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { }
        }
        var best = fixedDrives.OrderByDescending(d => d.FreeSpace).FirstOrDefault();
        return best != null ? InDriveRoot(best.Root) : "";
    }

    private static string InDriveRoot(string root)
    {
        const string name = "TarkovPriceOverlay-Maps";
        if ((root.Length >= 2 && root[1] == ':') || root.StartsWith(@"\\", StringComparison.Ordinal))
            return root.TrimEnd('\\', '/') + "\\" + name;
        return Path.Combine(root, name);
    }
}
