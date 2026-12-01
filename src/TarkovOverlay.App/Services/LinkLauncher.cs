using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Links;

namespace TarkovOverlay.App.Services;

/// <summary>Opens an item's Tarkov Wiki / tarkov.dev page in the default browser (validated https only).</summary>
public static class LinkLauncher
{
    public static bool OpenWiki(CatalogItem? item) => item != null && Open(ItemLinks.Wiki(item), "wiki", item.Name);
    public static bool OpenWikiPage(string? url) => ItemLinks.Safe(url, ItemLinks.WikiHost) is { } u && Open(u, "wiki page", url ?? "");
    public static bool OpenTarkovDev(CatalogItem? item) => item != null && Open(ItemLinks.TarkovDev(item), "tarkov.dev", item.Name);

    /// <summary>1.6.2: a map page on the community Tarkov Documents Map (https tarkovdocsmap.com only).</summary>
    public static bool OpenDocsMap(string? url) =>
        ItemLinks.Safe(url, TarkovOverlay.Maps.Docs.DocsMapData.Host) is { } u && Open(u, "documents map", url ?? "", checkedUrl: true);

    /// <summary>1.2.6: the GitHub release page from the update banner (only this repo's https pages).</summary>
    public static bool OpenRelease(string url) =>
        Uri.TryCreate(TarkovOverlay.Core.Updates.UpdateChecker.SafeUrl(url), UriKind.Absolute, out var u) && Open(u, "release page", "update", checkedUrl: true);

    private static bool Open(Uri u, string what, string name, bool checkedUrl = false)
    {
        if (!checkedUrl && !ItemLinks.IsLaunchable(u)) { Log.Write($"link: refused {what} URL for '{name}': {u}"); return false; }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
            Log.Write($"link: opened {what} for '{name}': {u.AbsoluteUri}");
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write($"link: couldn't open {u.AbsoluteUri}: {ex.Message}");
            return false;
        }
    }
}
