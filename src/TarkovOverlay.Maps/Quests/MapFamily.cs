using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;

namespace TarkovOverlay.Maps.Quests;

/// <summary>
/// Groups map variants that share a drawing (and should share quest pins): Factory / Night Factory / Infected
/// Factory, and Ground Zero / Ground Zero 21+ / the tutorial.
/// </summary>
public static class MapFamily
{
    public static string GroupKey(string? normalizedName)
    {
        var n = (normalizedName ?? "").Trim().ToLowerInvariant();
        if (n is "factory" || n.StartsWith("night-factory") || n.StartsWith("infected-factory")) return "factory";
        if (n.StartsWith("ground-zero")) return "ground-zero";
        return n;
    }

    /// <summary>
    /// Every tarkov.dev map id that belongs on the drawing for <paramref name="def"/> (day, night, 21+, infected,
    /// tutorial). Used so a Factory objective is not dropped when the Night Factory map is selected, and vice versa.
    /// </summary>
    public static List<string> IdsOnDrawing(MapFeed feed, IReadOnlyList<MapDefinition> defs, MapDefinition def)
    {
        var group = GroupKey(def.Key);
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in feed.Maps)
        {
            var resolved = MapDefinitionParser.Resolve(defs, m.NormalizedName);
            bool same = resolved?.Key == def.Key
                || GroupKey(m.NormalizedName) == group
                || def.AltMaps.Any(a => string.Equals(a, m.NormalizedName, StringComparison.OrdinalIgnoreCase));
            if (same && seen.Add(m.Id)) ids.Add(m.Id);
        }
        return ids;
    }
}
