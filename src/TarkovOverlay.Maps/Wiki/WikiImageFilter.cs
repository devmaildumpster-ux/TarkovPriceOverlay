namespace TarkovOverlay.Maps.Wiki;

/// <summary>
/// Drops trader portraits, icons, logos and other wiki chrome so the hover popup shows location / item photos.
/// </summary>
public static class WikiImageFilter
{
    private static readonly string[] RejectTokens =
    {
        "icon", "logo", "wordmark", "favicon", "discord", "facebook", "twitter", "reddit", "youtube",
        "site-background", "site-logo", "wiki.png", "fandom", "achievement", "banner", "button",
        "portrait", "avatar", "emote", "emoji", "stub", "ambox", "navbox", "checkbox",
    };

    private static readonly string[] TraderTokens =
    {
        "prapor", "therapist", "skier", "peacekeeper", "mechanic", "ragman", "jaeger", "fence",
        "lightkeeper", "light keeper", "btr driver", "ref portrait", "trader",
    };

    private static readonly string[] PreferTokens =
    {
        "location", "spawn", "inside", "room", "cache", "stash", "view", "marked", "closeup", "close-up",
        "factory", "customs", "woods", "shoreline", "interchange", "reserve", "lighthouse", "streets",
        "ground zero", "labs", "laboratory", "factory area",
    };

    public static bool Keep(WikiImage img)
    {
        var mime = (img.Mime ?? "").ToLowerInvariant();
        if (mime.Contains("svg") || mime.Contains("gif") && img.Width <= 64) return false;
        if (mime.Length > 0 && mime is not ("image/jpeg" or "image/jpg" or "image/png" or "image/webp" or "image/gif")) return false;
        if (img.Width > 0 && img.Height > 0 && img.Width < 80 && img.Height < 80) return false;
        var name = ((img.FileName ?? "") + " " + (img.Title ?? "")).ToLowerInvariant();
        if (RejectTokens.Any(t => name.Contains(t))) return false;
        if (TraderTokens.Any(t => name.Contains(t))) return false;
        return true;
    }

    public static IReadOnlyList<WikiImage> Select(IEnumerable<WikiImage> images, int max = 8) =>
        images.Where(Keep).OrderByDescending(Score).ThenByDescending(i => i.Width * i.Height).Take(max).ToList();

    public static int Score(WikiImage img)
    {
        int s = 0;
        var name = ((img.FileName ?? "") + " " + (img.Title ?? "") + " " + (img.Caption ?? "")).ToLowerInvariant();
        foreach (var t in PreferTokens) if (name.Contains(t)) s += 3;
        var mime = (img.Mime ?? "").ToLowerInvariant();
        if (mime is "image/jpeg" or "image/jpg") s += 1;
        if (img.Width >= 400 || img.Height >= 300) s += 1;
        return s;
    }

    public static string DisplayCaption(WikiImage img)
    {
        if (!string.IsNullOrWhiteSpace(img.Caption)) return img.Caption.Trim();
        var n = Path.GetFileNameWithoutExtension(img.FileName ?? img.Title ?? "");
        return n.Replace('_', ' ').Replace('-', ' ').Trim();
    }
}
