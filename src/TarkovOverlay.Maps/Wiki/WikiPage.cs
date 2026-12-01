using TarkovOverlay.Core.Links;

namespace TarkovOverlay.Maps.Wiki;

public sealed record WikiImage(string Title, string FileName, string Url, string? ThumbUrl, int Width, int Height, string? Mime, string? Caption);

public sealed record WikiPageImages(string PageTitle, string PageUrl, IReadOnlyList<WikiImage> Images, string? Note = null);

/// <summary>Page title and safe https URL from a task's wikiLink (escapefromtarkov.fandom.com only).</summary>
public static class WikiPage
{
    public static bool TryParse(string? wikiLink, out string title, out Uri url)
    {
        title = ""; url = null!;
        var u = ItemLinks.Safe(wikiLink, ItemLinks.WikiHost);
        if (u == null) return false;
        // /wiki/Postman_Pat_-_Part_1 or /wiki/Foo/Bar
        var path = u.AbsolutePath;
        const string prefix = "/wiki/";
        int at = path.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        var raw = path[(at + prefix.Length)..];
        if (raw.Length == 0) return false;
        if (raw.StartsWith("Special:", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("File:", StringComparison.OrdinalIgnoreCase)) return false;
        title = Uri.UnescapeDataString(raw).Replace('_', ' ');
        url = u;
        return !string.IsNullOrWhiteSpace(title);
    }

    /// <summary>MediaWiki query that lists images on a page, with thumbnail URLs at <paramref name="thumbWidth"/>.</summary>
    public static Uri QueryUri(string title, int thumbWidth = 480) =>
        new($"https://{ItemLinks.WikiHost}/api.php?action=query&generator=images&prop=imageinfo&iiprop=url|size|mime|extmetadata&gimlimit=50&iiurlwidth={thumbWidth}&redirects=1&titles={Uri.EscapeDataString(title)}&format=json");
}
