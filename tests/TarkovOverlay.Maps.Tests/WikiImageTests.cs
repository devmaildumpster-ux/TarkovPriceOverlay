using TarkovOverlay.Maps.Wiki;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class WikiImageTests
{
    [Theory]
    [InlineData("https://escapefromtarkov.fandom.com/wiki/Postman_Pat_-_Part_1", "Postman Pat - Part 1")]
    [InlineData("https://escapefromtarkov.fandom.com/wiki/Shortage", "Shortage")]
    public void TryParse_reads_the_page_title_from_a_safe_wiki_link(string url, string title)
    {
        Assert.True(WikiPage.TryParse(url, out var t, out var u));
        Assert.Equal(title, t);
        Assert.Equal("escapefromtarkov.fandom.com", u.Host);
    }

    [Theory]
    [InlineData("http://escapefromtarkov.fandom.com/wiki/Shortage")]
    [InlineData("https://evil.example/wiki/Shortage")]
    [InlineData("https://escapefromtarkov.fandom.com/wiki/Special:Search")]
    [InlineData("not a url")]
    public void TryParse_rejects_unsafe_or_special_links(string url) =>
        Assert.False(WikiPage.TryParse(url, out _, out _));

    [Fact]
    public void Filter_drops_trader_portraits_icons_and_tiny_logos_and_keeps_location_photos()
    {
        var images = WikiImageService.ParseMediaWiki(File.ReadAllText(Fx.Path("wiki_images_sample.json")), "Shortage");
        Assert.Equal(6, images.Count);
        var kept = WikiImageFilter.Select(images);
        Assert.DoesNotContain(kept, i => i.FileName.Contains("Prapor", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(kept, i => i.FileName.Contains("logo", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(kept, i => i.FileName.Contains("icon", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(kept, i => i.FileName.Contains("Mechanic", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(kept, i => i.FileName.Contains("Factory_Gate_3", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(kept, i => i.FileName.Contains("Office_window", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Gate 3 extract on Factory, looking in from the yard.", WikiImageFilter.DisplayCaption(kept.First(i => i.FileName.Contains("Factory"))));
        Assert.True(WikiImageFilter.Score(kept.First(i => i.FileName.Contains("Factory"))) > WikiImageFilter.Score(kept.First(i => i.FileName.Contains("Office"))));
    }

    [Fact]
    public async Task Service_caches_page_json_and_thumbs_and_works_offline_from_the_cache()
    {
        var dir = Directory.CreateTempSubdirectory("tpo-wiki-cache");
        try
        {
            var json = File.ReadAllText(Fx.Path("wiki_images_sample.json"));
            var http = new FakeWikiHttp(json, jpeg);
            var svc = new WikiImageService(dir.FullName, http);
            var link = "https://escapefromtarkov.fandom.com/wiki/Shortage";
            var page = await svc.GetPageImagesAsync(link);
            Assert.True(page.Images.Count >= 2);
            Assert.Equal(1, http.StringCalls);
            var thumb = await svc.GetThumbnailPathAsync(page.Images[0]);
            Assert.NotNull(thumb);
            Assert.True(File.Exists(thumb));
            Assert.Equal(1, http.ByteCalls);

            // second fetch hits disk, even if the network is gone
            http.Fail = true;
            var again = await svc.GetPageImagesAsync(link);
            Assert.Equal(page.Images.Count, again.Images.Count);
            var thumb2 = await svc.GetThumbnailPathAsync(again.Images[0]);
            Assert.Equal(thumb, thumb2);
            Assert.Equal(1, http.StringCalls);
            Assert.Equal(1, http.ByteCalls);
        }
        finally { try { dir.Delete(true); } catch { /* temp */ } }
    }

    [Fact]
    public async Task Service_refuses_a_non_wiki_host()
    {
        Assert.False(WikiImageService.IsAllowed(new Uri("https://evil.example/img.jpg")));
        Assert.True(WikiImageService.IsAllowed(new Uri("https://escapefromtarkov.fandom.com/api.php")));
        Assert.True(WikiImageService.IsAllowed(new Uri("https://static.wikia.nocookie.net/foo.jpg")));
        var dir = Directory.CreateTempSubdirectory("tpo-wiki-cache2");
        try
        {
            var http = new FakeWikiHttp("{}", jpeg);
            var svc = new WikiImageService(dir.FullName, http);
            var bad = new WikiImage("x", "x.jpg", "https://evil.example/x.jpg", null, 100, 100, "image/jpeg", null);
            Assert.Null(await svc.GetThumbnailPathAsync(bad));
            Assert.Equal(0, http.ByteCalls);
        }
        finally { try { dir.Delete(true); } catch { /* temp */ } }
    }

    private static readonly byte[] jpeg =
    {
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01,
        0xFF, 0xD9
    };

    private sealed class FakeWikiHttp : IWikiHttp
    {
        private readonly string _json;
        private readonly byte[] _bytes;
        public int StringCalls, ByteCalls;
        public bool Fail;
        public FakeWikiHttp(string json, byte[] bytes) { _json = json; _bytes = bytes; }
        public Task<string> GetStringAsync(Uri url, CancellationToken ct)
        {
            StringCalls++;
            if (Fail) throw new HttpRequestException("offline");
            return Task.FromResult(_json);
        }
        public Task<byte[]> GetBytesAsync(Uri url, CancellationToken ct)
        {
            ByteCalls++;
            if (Fail) throw new HttpRequestException("offline");
            return Task.FromResult(_bytes);
        }
    }
}
