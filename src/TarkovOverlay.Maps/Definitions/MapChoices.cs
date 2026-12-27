using TarkovOverlay.Maps.Data;

namespace TarkovOverlay.Maps.Definitions;

public static class MapChoices
{
    /// <summary>Union of the live drawing definitions and the bundled fallback, plus maps the live feed lists without a drawing.</summary>
    public static List<string> Build(IReadOnlyList<MapDefinition>? live, IReadOnlyList<MapDefinition> fallback, MapFeed? feed = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        void Add(string n)
        {
            if (!string.IsNullOrWhiteSpace(n) && !n.StartsWith("infected", StringComparison.OrdinalIgnoreCase) && seen.Add(n)) result.Add(n);
        }
        var all = (live ?? Array.Empty<MapDefinition>()).Concat(fallback).ToList();
        foreach (var d in all)
        {
            Add(d.Key);
            foreach (var a in d.AltMaps) Add(a);
        }
        Add("end-of-the-line");
        if (feed != null)
            foreach (var m in feed.Maps)
                if (MapDefinitionParser.Resolve(all, m.NormalizedName) == null) Add(m.NormalizedName);
        return result;
    }
}
