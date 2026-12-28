using System.Globalization;

namespace TarkovOverlay.Maps.Local.Generator;

/// <summary>One parsed "@@PROGRESS|phase|done|total|detail" line from the generator scripts.</summary>
public sealed record MapGeneratorProgress(string Phase, int Done, int Total, double Fraction, string Detail);

/// <summary>Parses the machine-readable progress lines printed by extract_map.py and render_map.py.</summary>
public static class MapGeneratorProgressParser
{
    public const string Prefix = "@@PROGRESS|";

    /// <summary>Returns the progress record, or null for ordinary log lines and malformed progress lines.</summary>
    public static MapGeneratorProgress? Parse(string? line)
    {
        if (line == null) return null;
        var s = line.Trim();
        if (!s.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        // phase | done | total | detail (detail may itself contain '|', keep it whole)
        var parts = s.Substring(Prefix.Length).Split('|', 4);
        if (parts.Length < 3) return null;
        var phase = parts[0].Trim().ToLowerInvariant();
        if (phase.Length == 0) return null;
        if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var done)) return null;
        if (!int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var total)) return null;
        if (done < 0) done = 0;
        if (total < 0) total = 0;
        var fraction = total > 0 ? Math.Clamp((double)done / total, 0, 1) : 0;
        var detail = parts.Length > 3 ? parts[3].Trim() : "";
        return new MapGeneratorProgress(phase, done, total, fraction, detail);
    }

    public static bool IsProgressLine(string? line) => line != null && line.TrimStart().StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Short human label for a phase id.</summary>
    public static string PhaseLabel(string phase) => phase switch
    {
        "setup" => "Setting up Python",
        "extract" => "Extracting scenes",
        "save" => "Saving extracted cache",
        "load" => "Loading extracted cache",
        "render" => "Rendering surface",
        "floors" => "Rendering floor layers",
        "overview" => "Preparing overview",
        "tiles" => "Rendering tiles",
        "done" => "Finishing",
        _ => phase,
    };
}
