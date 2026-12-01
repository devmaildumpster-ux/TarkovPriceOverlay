using SkiaSharp;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Docs;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Settings;
using TarkovOverlay.Maps.Wiki;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>1.6.2 document spawns: tarkov.dev positions + tarkovdocsmap.com screenshots. All data here is synthetic.</summary>
public class DocumentSpawnTests
{
    // Same shape as the site's public map-data.js, invented content.
    private const string SiteScript = """
        // header comment with a [bracket] and a "quote"
        const CATEGORY_COLORS={"Financial Doc":"#00bcd4","Tip":"#fff"};
        const MAPS = [
          { "id": "factory", "name": "Factory <b>Test</b>", "markers": [
            { "title": "Office [desk]", "x": 100, "y": 200, "category": "Financial Doc", "image": "factory/Office 1.webp",
              "description": "Under the \"lamp\" ]{", "requires": "Factory exit key", "markerId": "f1" },
            { "title": "Two types", "x": 110.5, "y": 220, "category": "Medical Doc", "categories": ["Medical Doc", "Test Doc"], "image": "/factory/Med.png" },
            { "title": "A tip", "x": 1, "y": 1, "category": "Tip", "image": "factory/tip.gif" },
            { "title": "Bad path", "x": 5, "y": 6, "category": "PMC Files", "image": "../etc/passwd.webp" },
            { "title": "No coords", "category": "Financial Doc" },
          ] },
          { "id": "icebreaker", "name": "Icebreaker", "wip": true, "markers": [] }
        ];
        const OTHER = [1,2,3];
        """;

    [Fact]
    public void Parse_reads_markers_and_keeps_only_document_categories()
    {
        var maps = DocsMapData.Parse(SiteScript);
        Assert.Equal(2, maps.Count);
        var f = maps[0];
        Assert.Equal("factory", f.Id);
        Assert.Equal("Factory Test", f.Name); // html stripped
        Assert.Equal(3, f.Markers.Count);      // tip and coordinate-less marker skipped
        var office = f.Markers[0];
        Assert.Equal("f1", office.Id);
        Assert.Equal("Office [desk]", office.Title);
        Assert.Equal(new[] { DocKind.Financial }, office.Kinds);
        Assert.Equal("Factory exit key", office.Requires);
        Assert.Equal("factory/Office 1.webp", office.Image);
        Assert.Equal(new[] { DocKind.Medical, DocKind.Test }, f.Markers[1].Kinds);
        Assert.Equal(110.5, f.Markers[1].X);
        Assert.Equal("factory/Med.png", f.Markers[1].Image);
        Assert.Null(f.Markers[2].Image); // traversal path dropped, marker kept
        Assert.True(maps[1].WorkInProgress);
    }

    [Fact]
    public void ExtractArray_is_string_aware_and_picks_the_named_declaration()
    {
        Assert.Equal("[1,2,3]", DocsMapData.ExtractArray(SiteScript, "OTHER"));
        var maps = DocsMapData.ExtractArray(SiteScript, "MAPS")!;
        Assert.StartsWith("[", maps);
        Assert.EndsWith("]", maps);
        Assert.Contains("icebreaker", maps);
        Assert.Equal("['a]', \"b[\"]", DocsMapData.ExtractArray("let MAPS=['a]', \"b[\"];", "MAPS"));
        Assert.Null(DocsMapData.ExtractArray("const MAPSX=[1]", "MAPS"));
        Assert.Null(DocsMapData.ExtractArray("", "MAPS"));
        Assert.Throws<FormatException>(() => DocsMapData.Parse("window.foo = 1;"));
    }

    [Theory]
    [InlineData("factory/Blueprint 1.webp", "https://tarkovdocsmap.com/factory/Blueprint%201.webp")]
    [InlineData("/customs/a.jpg?v=2", "https://tarkovdocsmap.com/customs/a.jpg?v=2")]
    [InlineData("customs/a.png?<script>", "https://tarkovdocsmap.com/customs/a.png")]
    [InlineData("../secret.webp", null)]
    [InlineData("//evil.example/x.webp", null)]
    [InlineData("https://evil.example/x.webp", null)]
    [InlineData("c:\\x.webp", null)]
    [InlineData("tips/clip.mp4", null)]
    [InlineData("", null)]
    public void ImageUri_only_builds_https_links_on_the_site(string path, string? expected)
    {
        Assert.Equal(expected, DocsMapData.ImageUri(path)?.AbsoluteUri);
    }

    [Fact]
    public void Site_map_ids_cover_tarkov_dev_names()
    {
        Assert.Equal("streets", DocsMapData.SiteMapIdFor("streets-of-tarkov"));
        Assert.Equal("factory", DocsMapData.SiteMapIdFor("night-factory"));
        Assert.Equal("ground-zero", DocsMapData.SiteMapIdFor("ground-zero-21"));
        Assert.Equal("labyrinth", DocsMapData.SiteMapIdFor("the-labyrinth"));
        Assert.Equal("lab", DocsMapData.SiteMapIdFor("the-lab"));
        Assert.Null(DocsMapData.SiteMapIdFor("no-such-map"));
        Assert.Equal("https://tarkovdocsmap.com/maps/customs", DocsMapData.SiteMapPage("customs").AbsoluteUri);
    }

    [Fact]
    public void Document_kinds_have_unique_items_categories_and_colours()
    {
        Assert.Equal(8, DocumentKinds.All.Count);
        Assert.Equal(8, DocumentKinds.All.Select(k => k.ItemId).Distinct().Count());
        Assert.Equal(8, DocumentKinds.All.Select(k => k.Rgb).Distinct().Count());
        foreach (var k in Enum.GetValues<DocKind>())
        {
            var i = DocumentKinds.Info(k);
            Assert.Equal(k, i.Kind);
            Assert.Same(i, DocumentKinds.ForItem(i.ItemId));
            Assert.Same(i, DocumentKinds.ForCategory(" " + i.DocsMapCategory + " "));
        }
        Assert.Equal(DocKind.Blueprints, DocumentKinds.ForItem("6a31824878450ec91c0ea1ae")!.Kind);
        Assert.Equal(DocKind.Pmc, DocumentKinds.ForCategory("PMC Files")!.Kind);
        Assert.Null(DocumentKinds.ForItem("6a3183258f113efdb7093622")); // "Classified documents": no spawns
        Assert.Null(DocumentKinds.ForItem(null));
        Assert.Null(DocumentKinds.ForCategory("Tip"));
    }

    private static MapInfo Map(string name, params LootLooseSpot[] loose) =>
        new("id-" + name, name, name, null, null, Array.Empty<ExtractInfo>(), Array.Empty<TransitInfo>(), Array.Empty<SwitchInfo>()) { LootLoose = loose };

    private static string Id(DocKind k) => DocumentKinds.Info(k).ItemId;

    [Fact]
    public void FromMap_keeps_only_spots_that_can_roll_a_document()
    {
        var info = Map("customs",
            new LootLooseSpot(new[] { "5449016a4bdc2d6f028b456f", Id(DocKind.User) }, new Vec3(1, 2, 3)),
            new LootLooseSpot(new[] { "5449016a4bdc2d6f028b456f" }, new Vec3(4, 5, 6)),
            new LootLooseSpot(new[] { Id(DocKind.Technical), Id(DocKind.Financial), Id(DocKind.Financial) }, new Vec3(7, 8, 9)));
        var list = DocumentSpawns.FromMap(info);
        Assert.Equal(2, list.Count);
        Assert.Equal(new[] { DocKind.User }, list[0].Kinds);
        Assert.Equal(new[] { DocKind.Financial, DocKind.Technical }, list[1].Kinds);
        Assert.Equal(new Vec3(7, 8, 9), list[1].Position);
        Assert.Empty(DocumentSpawns.FromMap(null));
    }

    [Fact]
    public void Build_without_site_data_still_gives_markers_and_says_why()
    {
        var info = Map("customs", new LootLooseSpot(new[] { Id(DocKind.User) }, new Vec3(1, 2, 3)));
        var set = DocumentSpawns.Build(info, null);
        Assert.Single(set.Spots);
        Assert.Null(set.Spots[0].Marker);
        Assert.Empty(set.Spots[0].SameTypeOnMap);
        Assert.Equal("customs", set.SiteMapId);
        Assert.Contains("unavailable", set.Note);
        Assert.Equal(DocumentKinds.Info(DocKind.User).Name, set.Spots[0].Label);
    }

    [Fact]
    public void Build_filters_by_kind_and_lists_same_type_pictures()
    {
        var info = Map("factory",
            new LootLooseSpot(new[] { Id(DocKind.Financial) }, new Vec3(0, 0, 0)),
            new LootLooseSpot(new[] { Id(DocKind.Medical) }, new Vec3(5, 0, 5)));
        var site = DocsMapData.Parse(SiteScript);
        var all = DocumentSpawns.Build(info, site);
        Assert.Equal(2, all.Spots.Count);
        Assert.Contains("too few", all.Note); // two points can't be lined up: no screenshot claimed
        Assert.All(all.Spots, s => Assert.Null(s.Marker));
        Assert.Equal("Office [desk]", Assert.Single(all.Spots[0].SameTypeOnMap).Title);
        Assert.Equal("Two types", Assert.Single(all.Spots[1].SameTypeOnMap).Title);
        var med = DocumentSpawns.Build(info, site, new HashSet<DocKind> { DocKind.Medical });
        Assert.Equal(DocKind.Medical, Assert.Single(med.Spots).Kinds[0]);
    }

    [Fact]
    public void Build_is_honest_about_maps_tarkov_dev_has_no_positions_for()
    {
        var site = new[] { new DocsMapMap("icebreaker", "Icebreaker", new[] { new DocsMapMarker("i1", "Bridge", 1, 2, new[] { DocKind.Pmc }, null, null, null) }, true) };
        var set = DocumentSpawns.Build(Map("icebreaker"), site);
        Assert.Empty(set.Spots);
        Assert.Contains("can't be placed", set.Note);
        Assert.Contains("No Battle Pass", DocumentSpawns.Build(Map("icebreaker"), null).Note);
        Assert.Contains("not loaded", DocumentSpawns.Build(null, site).Note);
    }

    // ---------- matcher math ----------
    [Fact]
    public void Similarity_maps_both_points_exactly_with_and_without_mirror()
    {
        (double X, double Z) a1 = (10, 20), a2 = (-30, 45);
        foreach (var refl in new[] { 1, -1 })
        {
            (double X, double Y) b1 = (500, 300), b2 = (380, 410);
            var m = DocSpawnMatcher.Similarity(a1, a2, b1, b2, refl)!;
            var p1 = DocSpawnMatcher.Apply(m, a1);
            var p2 = DocSpawnMatcher.Apply(m, a2);
            Assert.Equal(b1.X, p1.X, 6); Assert.Equal(b1.Y, p1.Y, 6);
            Assert.Equal(b2.X, p2.X, 6); Assert.Equal(b2.Y, p2.Y, 6);
            var expectedScale = Math.Sqrt(Math.Pow(120, 2) + Math.Pow(110, 2)) / Math.Sqrt(Math.Pow(40, 2) + Math.Pow(25, 2));
            Assert.Equal(expectedScale, DocSpawnMatcher.Scale(m), 6);
            Assert.Equal(refl, Math.Sign(m[0] * m[4] - m[1] * m[3]));
        }
        Assert.Null(DocSpawnMatcher.Similarity((1, 1), (1, 1), (0, 0), (5, 5), 1)); // degenerate
    }

    [Fact]
    public void LeastSquaresAffine_recovers_a_known_transform()
    {
        double[] t = { 2.5, 0.4, 300, -0.3, -2.2, 900 };
        var rnd = new Random(3);
        var a = Enumerable.Range(0, 12).Select(_ => (X: rnd.NextDouble() * 200 - 100, Z: rnd.NextDouble() * 200 - 100)).ToList();
        var b = a.Select(p => DocSpawnMatcher.Apply(t, p)).ToList();
        var m = DocSpawnMatcher.LeastSquaresAffine(a, b)!;
        for (int i = 0; i < 6; i++) Assert.Equal(t[i], m[i], 6);
        Assert.Null(DocSpawnMatcher.LeastSquaresAffine(new() { (0, 0), (1, 1), (2, 2) }, new() { (0, 0), (1, 1), (2, 2) })); // collinear
    }

    [Fact]
    public void Matcher_finds_main_map_and_an_inset_and_leaves_decoys_alone()
    {
        var rnd = new Random(7);
        var kinds = Enum.GetValues<DocKind>();
        var spawns = new List<(Vec3, IReadOnlyList<DocKind>)>();
        var markers = new List<DocsMapMarker>();
        var truth = new Dictionary<int, string>();
        // main picture: mirrored on z, scale 3.2 px/m, small rotation; 0.15 m-ish noise
        double ang = 0.08, s = 3.2;
        double[] main = { s * Math.Cos(ang), s * Math.Sin(ang), 1200, s * Math.Sin(ang), -s * Math.Cos(ang), 800 };
        double[] inset = { 6, 0, 2600, 0, -6, 300 }; // a zoomed building drawn in a corner
        for (int i = 0; i < 26; i++)
        {
            bool isInset = i >= 18;
            var p = isInset ? new Vec3(40 + rnd.NextDouble() * 30, 0, 40 + rnd.NextDouble() * 30)
                            : new Vec3(rnd.NextDouble() * 300 - 150, 0, rnd.NextDouble() * 300 - 150);
            var k = kinds[i % kinds.Length];
            spawns.Add((p, new[] { k }));
            var px = DocSpawnMatcher.Apply(isInset ? inset : main, (p.X + rnd.NextDouble() * 0.3 - 0.15, p.Z + rnd.NextDouble() * 0.3 - 0.15));
            var id = "m" + i;
            markers.Add(new DocsMapMarker(id, "Spot " + i, px.X, px.Y, new[] { k }, null, null, null));
            truth[i] = id;
        }
        // spawns the site doesn't list, and site markers far from anything
        for (int i = 0; i < 4; i++) spawns.Add((new Vec3(500 + i * 37, 0, -600 - i * 41), new[] { DocKind.Financial }));
        for (int i = 0; i < 4; i++) markers.Add(new DocsMapMarker("decoy" + i, "Decoy", -5000 - i * 90, 9000 + i * 70, new[] { DocKind.Financial }, null, null, null));
        markers.Reverse(); // order must not matter

        var r = DocSpawnMatcher.Match(spawns, markers);
        Assert.True(r.Models >= 2, r.Note);
        Assert.All(r.Matches, m => Assert.Equal(truth.GetValueOrDefault(m.SpawnIndex), m.Marker.Id));
        Assert.True(r.Matches.Count >= 24, r.Note);
        Assert.DoesNotContain(r.Matches, m => m.SpawnIndex >= 26 || m.Marker.Id.StartsWith("decoy"));
        Assert.All(r.Matches, m => Assert.InRange(m.ErrorMeters, 0, DocSpawnMatcher.MaxErrorMeters));
        Assert.Equal(r.Matches.Count, r.Matches.Select(m => m.Marker.Id).Distinct().Count()); // each picture used once
        // deterministic
        var again = DocSpawnMatcher.Match(spawns, markers);
        Assert.Equal(r.Matches.Select(m => (m.SpawnIndex, m.Marker.Id)), again.Matches.Select(m => (m.SpawnIndex, m.Marker.Id)));
    }

    [Fact]
    public void Matcher_claims_nothing_for_unrelated_point_clouds()
    {
        var rnd = new Random(11);
        var spawns = Enumerable.Range(0, 20).Select(i => (new Vec3(rnd.NextDouble() * 300, 0, rnd.NextDouble() * 300), (IReadOnlyList<DocKind>)new[] { (DocKind)(i % 8) })).ToList();
        var markers = Enumerable.Range(0, 20).Select(i => new DocsMapMarker("x" + i, "x", rnd.NextDouble() * 2000, rnd.NextDouble() * 2000, new[] { (DocKind)((i + 3) % 8) }, null, null, null)).ToList();
        var r = DocSpawnMatcher.Match(spawns, markers);
        Assert.True(r.Matches.Count < DocSpawnMatcher.MinPrimaryInliers, r.Note);
    }

    // ---------- service: download, cache, safety ----------
    private sealed class FakeHttp : IWikiHttp
    {
        public string Text = SiteScript;
        public byte[] Bytes = Array.Empty<byte>();
        public bool Fail;
        public readonly List<Uri> Seen = new();
        public Task<string> GetStringAsync(Uri url, CancellationToken ct)
        {
            Seen.Add(url);
            if (Fail) throw new HttpRequestException("offline");
            return Task.FromResult(Text);
        }
        public Task<byte[]> GetBytesAsync(Uri url, CancellationToken ct)
        {
            Seen.Add(url);
            if (Fail) throw new HttpRequestException("offline");
            return Task.FromResult(Bytes);
        }
    }

    private static byte[] MakeImage(SKEncodedImageFormat fmt, int w, int h)
    {
        using var bmp = new SKBitmap(w, h);
        using (var c = new SKCanvas(bmp)) { c.Clear(new SKColor(30, 140, 200)); }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(fmt, 90);
        return data.ToArray();
    }

    [Fact]
    public async Task Service_downloads_once_then_uses_disk_and_falls_back_to_stale_copy()
    {
        var dir = Directory.CreateTempSubdirectory("docs");
        try
        {
            var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
            var http = new FakeHttp();
            var svc = new DocsMapService(dir.FullName, http, () => now);
            var first = await svc.GetMapsAsync();
            Assert.Null(first.Note);
            Assert.Equal(2, first.Maps!.Count);
            Assert.Equal(DocsMapData.DataUri, Assert.Single(http.Seen));
            await svc.GetMapsAsync();
            Assert.Single(http.Seen); // memo

            // new instance, file still fresh on disk: no network
            var svc2 = new DocsMapService(dir.FullName, http, () => DateTime.UtcNow);
            Assert.Equal(2, (await svc2.GetMapsAsync()).Maps!.Count);
            Assert.Single(http.Seen);

            // past the TTL and offline: stale copy with an honest note
            http.Fail = true;
            var svc3 = new DocsMapService(dir.FullName, http, () => DateTime.UtcNow + DocsMapService.DataTtl + TimeSpan.FromHours(1));
            var stale = await svc3.GetMapsAsync();
            Assert.NotNull(stale.Maps);
            Assert.Contains("saved", stale.Note);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Service_reports_a_changed_or_missing_site_without_throwing()
    {
        var dir = Directory.CreateTempSubdirectory("docs");
        try
        {
            var http = new FakeHttp { Text = "<html>maintenance</html>" };
            var r = await new DocsMapService(dir.FullName, http).GetMapsAsync();
            Assert.Null(r.Maps);
            Assert.Contains("Spawn markers still work", r.Note);
            http.Text = "const MAPS=[{\"id\":\"customs\",\"markers\":[{\"x\":1,\"y\":2,\"category\":\"Tip\"}]}];";
            Assert.Null((await new DocsMapService(dir.FullName, http).GetMapsAsync()).Maps); // no document spots at all
            http.Fail = true;
            Assert.Null((await new DocsMapService(dir.FullName, http).GetMapsAsync()).Maps);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Screenshots_are_reencoded_to_jpeg_cached_and_html_is_rejected()
    {
        var dir = Directory.CreateTempSubdirectory("docs");
        try
        {
            var http = new FakeHttp { Bytes = MakeImage(SKEncodedImageFormat.Webp, 1400, 700) };
            var svc = new DocsMapService(dir.FullName, http);
            var marker = new DocsMapMarker("a", "A", 1, 2, new[] { DocKind.Test }, "lab/Test 1.webp", null, null);
            var path = await svc.GetScreenshotPathAsync(marker);
            Assert.NotNull(path);
            var bytes = File.ReadAllBytes(path!);
            Assert.True(bytes[0] == 0xFF && bytes[1] == 0xD8, "saved as JPEG for WPF");
            using (var bmp = SKBitmap.Decode(bytes))
            {
                Assert.Equal(DocsMapService.ShownWidth, bmp.Width);
                Assert.Equal(360, bmp.Height);
            }
            Assert.Equal("https://tarkovdocsmap.com/lab/Test%201.webp", Assert.Single(http.Seen).AbsoluteUri);
            Assert.Equal(path, await svc.GetScreenshotPathAsync(marker));
            Assert.Single(http.Seen); // second time from disk

            http.Bytes = System.Text.Encoding.UTF8.GetBytes("<!doctype html><html>not found</html>");
            Assert.Null(await svc.GetScreenshotPathAsync(marker with { Image = "lab/missing.webp" }));
            Assert.Null(await svc.GetScreenshotPathAsync(marker with { Image = null }));
            http.Fail = true;
            Assert.Null(await svc.GetScreenshotPathAsync(marker with { Image = "lab/other.png" }));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Reencode_keeps_small_images_and_rejects_junk()
    {
        var png = MakeImage(SKEncodedImageFormat.Png, 300, 200);
        Assert.True(DocsMapService.LooksLikeImage(png));
        using (var bmp = SKBitmap.Decode(DocsMapService.Reencode(png, 720)!)) Assert.Equal(300, bmp.Width);
        Assert.Null(DocsMapService.Reencode(new byte[] { 1, 2, 3 }, 720));
        Assert.False(DocsMapService.LooksLikeImage(System.Text.Encoding.ASCII.GetBytes("<html><body></body></html>")));
        Assert.True(DocsMapService.LooksLikeImage(MakeImage(SKEncodedImageFormat.Webp, 20, 20)));
    }

    [Theory]
    [InlineData("https://tarkovdocsmap.com/map-data.js", true)]
    [InlineData("https://tarkovdocsmap.com/customs/a.webp", true)]
    [InlineData("https://tarkovdocsmap.com/api/markers", false)]
    [InlineData("https://tarkovdocsmap.com/API/x", false)]
    [InlineData("http://tarkovdocsmap.com/map-data.js", false)]
    [InlineData("https://tarkovdocsmap.com.evil.example/x.webp", false)]
    [InlineData("https://example.com/x.webp", false)]
    public void Only_the_sites_public_files_are_fetched(string url, bool ok)
    {
        Assert.Equal(ok, DocsMapService.IsAllowed(new Uri(url)));
    }

    // ---------- toggle persistence ----------
    [Fact]
    public void Docs_toggle_is_off_by_default_and_survives_a_restart()
    {
        Assert.False(new MapSettings().ShowDocumentSpawns);
        var dir = Directory.CreateTempSubdirectory("ms");
        try
        {
            var path = Path.Combine(dir.FullName, "map-settings.json");
            File.WriteAllText(path, "{\"Schema\":2,\"ShowQuests\":true}"); // settings from before 1.6.2
            var store = new MapSettingsStore(path);
            Assert.False(store.Settings.ShowDocumentSpawns);
            store.Settings.ShowDocumentSpawns = true;
            store.Save();
            Assert.True(new MapSettingsStore(path).Settings.ShowDocumentSpawns);
            Assert.Contains("\"ShowDocumentSpawns\": true", File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }
}
