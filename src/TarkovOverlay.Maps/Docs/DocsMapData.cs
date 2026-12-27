using System.Text.Json;

namespace TarkovOverlay.Maps.Docs;

/// <summary>A spot on the community Tarkov Documents Map (tarkovdocsmap.com): pixel position on that site's own map picture.</summary>
public sealed record DocsMapMarker(string Id, string Title, double X, double Y, IReadOnlyList<DocKind> Kinds, string? Image, string? Description, string? Requires);

public sealed record DocsMapMap(string Id, string Name, IReadOnlyList<DocsMapMarker> Markers, bool WorkInProgress);

/// <summary>
/// Parses the site's public static data file (https://tarkovdocsmap.com/map-data.js: <c>const MAPS=[…];</c>). Only the
/// document markers are kept; tips, division arrows and unknown categories are skipped. Never executes the script.
/// </summary>
public static class DocsMapData
{
    public const string Host = "tarkovdocsmap.com";
    public static readonly Uri DataUri = new($"https://{Host}/map-data.js");

    /// <summary>tarkovdocsmap.com map id → tarkov.dev normalized map names that share that map's spawns.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> MapIds = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["streets"] = new[] { "streets-of-tarkov" },
        ["customs"] = new[] { "customs" },
        ["interchange"] = new[] { "interchange" },
        ["factory"] = new[] { "factory", "night-factory" },
        ["labyrinth"] = new[] { "the-labyrinth" },
        ["lab"] = new[] { "the-lab" },
        ["ground-zero"] = new[] { "ground-zero", "ground-zero-21" },
        ["reserve"] = new[] { "reserve" },
        ["lighthouse"] = new[] { "lighthouse" },
        ["shoreline"] = new[] { "shoreline" },
        ["woods"] = new[] { "woods" },
        ["icebreaker"] = new[] { "icebreaker" },
    };

    public static string? SiteMapIdFor(string? normalizedName) =>
        normalizedName == null ? null : MapIds.FirstOrDefault(kv => kv.Value.Contains(normalizedName, StringComparer.OrdinalIgnoreCase)).Key;

    public static Uri SiteMapPage(string siteMapId) => new($"https://{Host}/maps/{Uri.EscapeDataString(siteMapId)}");

    /// <summary>Season 1 community markers (<c>MAPS</c>).</summary>
    public static IReadOnlyList<DocsMapMap> Parse(string script) => ParseNamed(script, "MAPS");

    /// <summary>Season 2 community markers, read at runtime. Empty when the site doesn't publish them or they can't be read.</summary>
    public static IReadOnlyList<DocsMapMap> ParseSeason2(string script)
    {
        if (ExtractArray(script, "SEASON_2_MAPS") == null) return Array.Empty<DocsMapMap>();
        try { return ParseNamed(script, "SEASON_2_MAPS"); }
        catch (JsonException) { return Array.Empty<DocsMapMap>(); }
    }

    private static IReadOnlyList<DocsMapMap> ParseNamed(string script, string name)
    {
        var json = ExtractArray(script, name) ?? throw new FormatException($"map-data.js has no {name} array");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        var list = new List<DocsMapMap>();
        foreach (var m in doc.RootElement.EnumerateArray())
        {
            if (m.ValueKind != JsonValueKind.Object) continue;
            var id = Str(m, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            var markers = new List<DocsMapMarker>();
            if (m.TryGetProperty("markers", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                int n = 0;
                foreach (var mk in arr.EnumerateArray())
                {
                    n++;
                    if (mk.ValueKind != JsonValueKind.Object) continue;
                    if (Num(mk, "x") is not { } x || Num(mk, "y") is not { } y) continue;
                    var kinds = new List<DocKind>();
                    if (DocumentKinds.ForCategory(Str(mk, "category")) is { } k0) kinds.Add(k0.Kind);
                    if (mk.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                        foreach (var c in cats.EnumerateArray())
                            if (c.ValueKind == JsonValueKind.String && DocumentKinds.ForCategory(c.GetString()) is { } k && !kinds.Contains(k.Kind)) kinds.Add(k.Kind);
                    if (kinds.Count == 0) continue; // tips, arrows, "Unknown"
                    markers.Add(new DocsMapMarker(Str(mk, "markerId") ?? $"{id}#{n}", Clean(Str(mk, "title")) ?? "Document spot", x, y, kinds,
                        SafeImagePath(Str(mk, "image")), Clean(Str(mk, "description")), Clean(Str(mk, "requires"))));
                }
            }
            list.Add(new DocsMapMap(id, Clean(Str(m, "name")) ?? id, markers, m.TryGetProperty("wip", out var w) && w.ValueKind == JsonValueKind.True));
        }
        return list;
    }

    /// <summary>The https URL of a marker's screenshot on the site, or null for anything that isn't a plain relative image path.</summary>
    public static Uri? ImageUri(string? relativePath)
    {
        var p = SafeImagePath(relativePath);
        if (p == null) return null;
        var parts = p.Split('?', 2);
        var path = string.Join('/', parts[0].Split('/').Select(Uri.EscapeDataString));
        var query = parts.Length > 1 && System.Text.RegularExpressions.Regex.IsMatch(parts[1], "^[A-Za-z0-9=&._-]{1,80}$") ? "?" + parts[1] : "";
        return new Uri($"https://{Host}/{path}{query}");
    }

    internal static string? SafeImagePath(string? p)
    {
        if (string.IsNullOrWhiteSpace(p)) return null;
        p = p.Trim();
        if (p.StartsWith("//", StringComparison.Ordinal)) return null; // protocol-relative link to another host
        p = p.TrimStart('/');
        if (p.Contains("..", StringComparison.Ordinal) || p.Contains(':') || p.Contains('\\')) return null;
        var bare = p.Split('?')[0].ToLowerInvariant();
        if (!(bare.EndsWith(".webp") || bare.EndsWith(".png") || bare.EndsWith(".jpg") || bare.EndsWith(".jpeg"))) return null; // no gif/video tips
        return p;
    }

    /// <summary>Finds <c>const NAME=[ … ]</c> and returns the bracketed JSON text (string-aware bracket matching).</summary>
    internal static string? ExtractArray(string script, string name)
    {
        if (string.IsNullOrEmpty(script)) return null;
        int at = -1;
        foreach (var decl in new[] { "const ", "let ", "var " })
        {
            int i = 0;
            while ((i = script.IndexOf(decl + name, i, StringComparison.Ordinal)) >= 0)
            {
                int j = i + decl.Length + name.Length;
                while (j < script.Length && char.IsWhiteSpace(script[j])) j++;
                if (j < script.Length && script[j] == '=')
                {
                    j++;
                    while (j < script.Length && char.IsWhiteSpace(script[j])) j++;
                    if (j < script.Length && script[j] == '[') { at = j; break; }
                }
                i = j;
            }
            if (at >= 0) break;
        }
        if (at < 0) return null;
        int depth = 0; bool inStr = false; char quote = '"';
        for (int k = at; k < script.Length; k++)
        {
            char c = script[k];
            if (inStr)
            {
                if (c == '\\') { k++; continue; }
                if (c == quote) inStr = false;
                continue;
            }
            if (c is '"' or '\'') { inStr = true; quote = c; continue; }
            if (c is '[' or '{') depth++;
            else if (c is ']' or '}')
            {
                depth--;
                if (depth == 0) return script[at..(k + 1)];
            }
        }
        return null;
    }

    private static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static double? Num(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = System.Text.RegularExpressions.Regex.Replace(s, @"<[^>]*>", " ");
        t = System.Net.WebUtility.HtmlDecode(t);
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length > 300) t = t[..297] + "…";
        return t.Length == 0 ? null : t;
    }
}
