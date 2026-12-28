namespace TarkovOverlay.Maps.Local.Generator;

/// <summary>Detail level of the generated tile pyramid.</summary>
public enum MapGeneratorQuality
{
    /// <summary>50 / 32 / 24 px/m for small / medium / large maps.</summary>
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
    public double DetailPixelsPerMetre(MapGeneratorQuality quality) => MapGeneratorCatalog.DetailPixelsPerMetre(Size, quality);
}

/// <summary>The 11 maps supported by the local HD map generator, with their default detail tiers.</summary>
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
        _ => size switch { MapSizeClass.Small => 50, MapSizeClass.Medium => 32, _ => 24 },
    };

    public static string QualityLabel(MapGeneratorQuality quality) => quality switch
    {
        MapGeneratorQuality.Balanced => "Balanced (32 / 24 / 16 px/m)",
        MapGeneratorQuality.Fast => "Fast (16 px/m)",
        _ => "High (50 / 32 / 24 px/m)",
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

    /// <summary>Default output folder: %LOCALAPPDATA%\TarkovPriceOverlay\local-maps.</summary>
    public static string DefaultOutputFolder()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local)) local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(local, "TarkovPriceOverlay", "local-maps");
    }
}
