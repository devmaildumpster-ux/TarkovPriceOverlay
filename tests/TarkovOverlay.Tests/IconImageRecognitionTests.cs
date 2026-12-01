using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Detection;
using TarkovOverlay.Core.Matching;
using TarkovOverlay.Core.Settings;
using TarkovOverlay.Tests.Fixtures;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>
/// 1.6.1: prefer Tarkov's black framed hover tooltip over neighbouring stash labels, and break remaining
/// ties with the highlighted cell's grid size and a colour-aware icon comparison.
/// </summary>
public class IconImageRecognitionTests
{
    // --- catalog helpers ---------------------------------------------------

    private static CatalogItem Item(string id, string name, string shortName, int w, int h, params string[] types) => new()
    {
        Id = id, Name = name, ShortName = shortName, Width = w, Height = h, Types = types,
    };

    private static readonly CatalogItem Fmj = Item("fmj", "5.56x45mm FMJ", "FMJ", 1, 1, "ammo", "noFlea");
    private static readonly CatalogItem Hp = Item("hp", "5.56x45mm HP", "HP", 1, 1, "ammo", "noFlea");
    private static readonly CatalogItem M855 = Item("m855", "5.56x45mm M855", "M855", 1, 1, "ammo", "noFlea");
    private static readonly CatalogItem M995 = Item("m995", "5.56x45mm M995", "M995", 1, 1, "ammo", "noFlea");
    private static readonly CatalogItem Rifle = Item("m4", "Colt M4A1 5.56x45 assault rifle", "M4A1", 1, 1, "gun", "wearable");
    private static readonly CatalogItem RifleReal = Item("m4real", "Colt M4A1 5.56x45 assault rifle (preset)", "M4A1", 4, 2, "preset", "gun");
    private static readonly CatalogItem Upper = Item("upper", "M4A1 5.56x45 upper receiver", "M4A1", 2, 1, "mods");
    private static readonly CatalogItem Sight = Item("sight", "M4A1 front sight with gas block", "M4A1", 1, 1, "mods");

    private static ItemIndex Index(params CatalogItem[] items) => new(items);

    // --- stash scene -------------------------------------------------------

    /// <summary>Reconstructs the reported stash hover: 1×1 FMJ under a 4×2 M4A1, tooltip clearly <c>5.56x45mm FMJ</c>.</summary>
    private static (SyntheticScene scene, PixelRect tooltip, PixelRect bullet, PixelRect rifle, int cx, int cy, int pitch)
        FmjStashScene()
    {
        // Dark stash, not the random inventory fill — we need a stable grid and a highlighted 1×1.
        var scene = new SyntheticScene(640, 400, scale: 1, seed: 3, inventory: false);
        int pitch = 64;
        // Fill empty cells slightly darker than a highlighted item.
        scene.Image.Fill(new PixelRect(0, 0, scene.Image.Width, scene.Image.Height), 28, 28, 28);
        scene.DrawStashGrid(pitch);

        // 4×2 rifle occupying columns 1–4, rows 1–2 (y starts at 64).
        int rx = pitch, ry = pitch;
        var rifle = scene.DrawItemFootprint(rx, ry, pitch, 4, 2, 22, 24, 22, shortName: "M4A1", bottomLeft: "556x45NATO", bottomRight: "29/30");
        scene.DrawRifleSilhouette(rifle, 40, 48, 36);

        // Neighbours: GEN M3 left of the bullet, HP right, M4SD-K further right.
        scene.DrawItemFootprint(0, ry + 2 * pitch, pitch, 1, 2, 40, 38, 34, shortName: "GEN M3");
        var bullet = scene.DrawItemFootprint(rx, ry + 2 * pitch, pitch, 1, 1, 50, 48, 44, shortName: "FMJ", highlight: true);
        scene.DrawBullet(bullet, 180, 140, 70, 210, 150, 60); // brass / copper-tipped FMJ
        scene.DrawItemFootprint(rx + pitch, ry + 2 * pitch, pitch, 1, 1, 48, 48, 52, shortName: "HP");
        scene.DrawItemFootprint(rx + 2 * pitch, ry + 2 * pitch, pitch, 2, 1, 36, 36, 38, shortName: "M4SD-K");

        // Tooltip sits just above the 1×1 bullet (between the rifle's bottom edge and the cell).
        var tip = scene.DrawTooltip(bullet.X + 8, bullet.Y - 36, "5.56x45mm FMJ");
        int cx = bullet.X + bullet.Width / 2;
        int cy = bullet.Y + bullet.Height / 2;
        return (scene, tip, bullet, rifle, cx, cy, pitch);
    }

    [Fact]
    public void StashScene_PrefersFramedFmjTooltip_NotM4A1CellOrNeighbourLabels()
    {
        var (scene, tip, bullet, rifle, cx, cy, _) = FmjStashScene();
        var det = TooltipDetector.Detect(scene.Image, cx, cy, dpiScale: 1, wideRetry: false);
        Assert.Equal(DetectionStatus.Found, det.Status);
        Assert.NotNull(det.Best);
        // The accepted interior must cover the FMJ tooltip we drew, not the 4×2 rifle or a 64 px cell.
        var got = det.Best!.Interior;
        var overlap = got.Intersect(tip);
        Assert.False(overlap.IsEmpty);
        int tipArea = tip.Width * tip.Height;
        Assert.True(overlap.Width * overlap.Height >= 0.7 * tipArea,
            $"expected tooltip at {tip}, got {got} (reason {det.Best.Reason}, score {det.Best.Score})");
        Assert.True(got.Height <= 52, $"tooltip should be a compact name box, got height {got.Height}");
        Assert.True(got.Width * got.Height < rifle.Width * rifle.Height / 2, "must not accept the 4×2 rifle cell");
    }

    [Fact]
    public void StashScene_HighlightedCell_Is1x1Bullet_Not4x2Rifle()
    {
        var (scene, tip, bullet, rifle, cx, cy, pitch) = FmjStashScene();
        var cell = HighlightedCellLocator.Locate(scene.Image, cx, cy, tip, screenHeight: 1080);
        Assert.NotNull(cell);
        Assert.Equal(1, cell!.CellsWide);
        Assert.Equal(1, cell.CellsTall);
        var hit = cell.Bounds.Intersect(bullet);
        Assert.False(hit.IsEmpty);
        Assert.True(hit.Width * hit.Height >= 0.5 * bullet.Width * bullet.Height);
        Assert.True(cell.Bounds.Width <= pitch + 2 && cell.Bounds.Height <= pitch + 2,
            $"1×1 cell should be about {pitch} px, got {cell.Bounds}");
        // Must not have grown into the rifle above.
        Assert.True(cell.Bounds.Intersect(rifle).IsEmpty || cell.Bounds.Height <= pitch + 2);
    }

    [Fact]
    public void StashScene_ExactTooltipName_ResolvesToFmj_NotM4A1()
    {
        var index = Index(Fmj, Hp, M855, M995, Rifle, Upper, Sight);
        var match = index.Match("5.56x45mm FMJ");
        Assert.Equal(MatchKind.Verified, match.Kind);
        Assert.Equal(Fmj.Id, match.Single!.Id);
    }

    [Fact]
    public async Task StashScene_SeveralM4A1Candidates_RejectedFor1x1BulletCell()
    {
        var (scene, tip, bullet, _, cx, cy, _) = FmjStashScene();
        var cell = HighlightedCellLocator.Locate(scene.Image, cx, cy, tip, screenHeight: 1080);
        Assert.NotNull(cell);
        var several = new MatchResult(MatchKind.Several, new[] { Rifle, Upper, Sight }, "M4A1");
        var icons = MemoryIcons(Rifle, Upper, Sight, Fmj);
        var after = await IconVisualTiebreaker.ApplyAsync(several, cell, icons, enabled: true);
        Assert.NotEqual(MatchKind.Several, after.Kind);
        Assert.DoesNotContain(after.Items, i => i.Id == Rifle.Id);
        Assert.DoesNotContain(after.Items, i => i.Id == Upper.Id);
        // A 1×1 gas-block leftover with a poor visual score should not stay as the card either.
        if (after.Kind != MatchKind.None)
            Assert.DoesNotContain(after.Items, i => i.Name.Contains("M4A1", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task StashScene_SeveralAmmoIncludingFmj_PicksBrassFmjByColor()
    {
        var (scene, tip, bullet, _, cx, cy, _) = FmjStashScene();
        var cell = HighlightedCellLocator.Locate(scene.Image, cx, cy, tip, screenHeight: 1080);
        Assert.NotNull(cell);
        var several = new MatchResult(MatchKind.Several, new[] { Fmj, Hp, M855, M995, Rifle }, "5.56x45mm");
        var icons = new MemoryIconSource();
        icons.Add(Fmj, BrassBullet());
        icons.Add(Hp, SilverBullet());
        icons.Add(M855, TippedBullet(40, 160, 50));
        icons.Add(M995, TippedBullet(20, 20, 20));
        icons.Add(Rifle, RifleIcon());
        var after = await IconVisualTiebreaker.ApplyAsync(several, cell, icons, enabled: true);
        Assert.True(after.Items.Count >= 1);
        Assert.Equal(Fmj.Id, after.Items[0].Id);
        Assert.DoesNotContain(after.Items, i => i.Id == Rifle.Id);
    }

    [Fact]
    public async Task VerifiedFullName_IsNeverOverridden()
    {
        var verified = new MatchResult(MatchKind.Verified, new[] { Fmj }, "5.56x45mm FMJ");
        var cell = new HighlightedCell(new PixelRect(0, 0, 256, 128), 64, 4, 2, RifleIcon());
        var icons = MemoryIcons(Fmj, Rifle);
        var after = await IconVisualTiebreaker.ApplyAsync(verified, cell, icons, enabled: true);
        Assert.Same(verified, after);
        Assert.Equal(MatchKind.Verified, after.Kind);
        Assert.Equal(Fmj.Id, after.Single!.Id);
    }

    [Fact]
    public async Task DisabledToggle_LeavesMatchUnchanged()
    {
        var several = new MatchResult(MatchKind.Several, new[] { Rifle, Upper, Sight }, "M4A1");
        var cell = new HighlightedCell(new PixelRect(0, 0, 64, 64), 64, 1, 1, BrassBullet());
        var after = await IconVisualTiebreaker.ApplyAsync(several, cell, MemoryIcons(Rifle, Upper, Sight), enabled: false);
        Assert.Same(several, after);
    }

    [Fact]
    public void DefaultSettings_IconImageMatching_On()
    {
        Assert.True(new AppSettings().IconImageMatching);
    }

    // --- shape / aspect ----------------------------------------------------

    [Fact]
    public void ShapeScore_1x1Cell_Rejects4x2AndGunsReportedAs1x1()
    {
        var cell = new HighlightedCell(new PixelRect(0, 0, 64, 64), 64, 1, 1, BrassBullet());
        Assert.Equal(1.0, IconVisualTiebreaker.ShapeScore(Fmj, cell));
        Assert.True(IconVisualTiebreaker.ShapeScore(Upper, cell) < 0.4, "2×1 upper must not fit a 1×1 cell");
        Assert.True(IconVisualTiebreaker.ShapeScore(RifleReal, cell) < 0.2, "4×2 preset must not fit a 1×1 cell");
        // tarkov.dev lists the base M4A1 rifle as 1×1; the gun-type heuristic still rejects it.
        Assert.True(IconVisualTiebreaker.ShapeScore(Rifle, cell) <= 0.05);
    }

    [Fact]
    public void ShapeScore_4x2Cell_RejectsAmmo()
    {
        var cell = new HighlightedCell(new PixelRect(0, 0, 256, 128), 64, 4, 2, RifleIcon());
        Assert.True(IconVisualTiebreaker.ShapeScore(Fmj, cell) <= 0.05);
        Assert.Equal(1.0, IconVisualTiebreaker.ShapeScore(RifleReal, cell));
    }

    // --- visual comparer ---------------------------------------------------

    [Fact]
    public void VisualComparer_MasksCorners_AndDistinguishesAmmoTipColors()
    {
        var brass = BrassBullet();
        var black = TippedBullet(20, 20, 20);
        var green = TippedBullet(40, 160, 50);
        // Paint a fake short-name / stack in the corners of a copy — the mask must ignore them.
        var brassLabeled = BrassBullet();
        PaintCorner(brassLabeled, topRight: true, bottomRight: true, bottomLeft: true);

        double same = IconVisualComparer.ScoreImages(brass, brassLabeled);
        double vsBlack = IconVisualComparer.ScoreImages(brass, black);
        double vsGreen = IconVisualComparer.ScoreImages(brass, green);
        double blackVsGreen = IconVisualComparer.ScoreImages(black, green);
        Assert.True(same > 0.85, $"corner labels should be masked (score {same:0.00})");
        Assert.True(same > vsBlack + 0.08, $"brass vs self-with-labels ({same:0.00}) should beat brass vs black tip ({vsBlack:0.00})");
        Assert.True(same > vsGreen + 0.08, $"brass vs self ({same:0.00}) should beat brass vs green tip ({vsGreen:0.00})");
        Assert.True(blackVsGreen < 0.92, $"black vs green tip should not be near-identical ({blackVsGreen:0.00})");
    }

    // --- cache / offline ---------------------------------------------------

    [Fact]
    public async Task IconCache_RoundTrip_AndOfflineFallback()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tpo-icon-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var png = EncodePng(BrassBullet());
            var linked = new CatalogItem
            {
                Id = "fmj-cache", Name = "5.56x45mm FMJ", ShortName = "FMJ", Width = 1, Height = 1,
                Types = new[] { "ammo" }, IconLink = "https://example.test/fmj-icon.webp",
            };
            var handler = new ScriptedHandler(png);
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) })
            using (var cache = new ItemIconCache(dir, http))
            {
                var img = await cache.GetAsync(linked);
                Assert.NotNull(img);
                Assert.Equal(1, handler.Hits);
                // Second call is memory / disk — no extra HTTP.
                var img2 = await cache.GetAsync(linked);
                Assert.NotNull(img2);
                Assert.Equal(1, handler.Hits);
            }

            // New cache, no network: reads the bytes left on disk.
            using var offlineHttp = new HttpClient(new FailHandler()) { Timeout = TimeSpan.FromMilliseconds(200) };
            using var offline = new ItemIconCache(dir, offlineHttp);
            var disk = await offline.GetAsync(linked);
            Assert.NotNull(disk);
            Assert.True(disk!.Width >= 8 && disk.Height >= 8);

            // Unknown item + failed HTTP: graceful null, no throw.
            var missing = new CatalogItem
            {
                Id = "missing", Name = "Nope", IconLink = "https://example.test/nope.webp",
            };
            Assert.Null(await offline.GetAsync(missing));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task IconCache_NetworkFailure_ReturnsNull()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tpo-icon-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var linked = new CatalogItem { Id = "offline", Name = "X", IconLink = "https://example.test/x.webp" };
            using var http = new HttpClient(new FailHandler()) { Timeout = TimeSpan.FromMilliseconds(200) };
            using var cache = new ItemIconCache(dir, http);
            Assert.Null(await cache.GetAsync(linked));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void FeedParser_ReadsIconLinks()
    {
        const string json = """
            {"data":{"items":[
              {"id":"fmj","name":"5.56x45mm FMJ","shortName":"FMJ","width":1,"height":1,
               "iconLink":"https://assets.tarkov.dev/fmj-icon.webp",
               "gridImageLink":"https://assets.tarkov.dev/fmj-grid-image.webp"}
            ]}}
            """;
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var parsed = FeedParser.ParseItems(doc, null);
        var item = Assert.Single(parsed.Items.Values);
        Assert.Equal("https://assets.tarkov.dev/fmj-icon.webp", item.IconLink);
        Assert.Equal("https://assets.tarkov.dev/fmj-grid-image.webp", item.GridImageLink);
    }

    [Fact]
    public void Codec_DecodesPng()
    {
        var src = BrassBullet();
        var png = EncodePng(src);
        var got = IconImageCodec.TryDecode(png);
        Assert.NotNull(got);
        Assert.Equal(src.Width, got!.Width);
        Assert.Equal(src.Height, got.Height);
        // Centre of the brass body should stay warm, not the dark backdrop.
        var (r, g, b) = got.Get(src.Width / 2, src.Height / 2 + 8);
        Assert.True(r > 100 && r > b, $"expected brass centre, got {r},{g},{b}");
    }

    // --- image / HTTP helpers ---------------------------------------------

    private static RgbImage BrassBullet() => TippedBullet(210, 150, 60, bodyR: 180, bodyG: 140, bodyB: 70);

    private static RgbImage SilverBullet() => TippedBullet(200, 200, 210, bodyR: 170, bodyG: 170, bodyB: 180);

    private static RgbImage TippedBullet(byte tipR, byte tipG, byte tipB, byte bodyR = 180, byte bodyG = 140, byte bodyB = 70)
    {
        var img = new RgbImage(64, 64);
        img.Fill(new PixelRect(0, 0, 64, 64), 36, 36, 36);
        img.Fill(new PixelRect(26, 22, 12, 28), bodyR, bodyG, bodyB);
        img.Fill(new PixelRect(26, 14, 12, 10), tipR, tipG, tipB);
        return img;
    }

    private static RgbImage RifleIcon()
    {
        var img = new RgbImage(64, 64);
        img.Fill(new PixelRect(0, 0, 64, 64), 36, 36, 36);
        img.Fill(new PixelRect(4, 28, 56, 10), 50, 55, 45);
        img.Fill(new PixelRect(8, 38, 10, 16), 50, 55, 45);
        return img;
    }

    private static void PaintCorner(RgbImage img, bool topRight, bool bottomRight, bool bottomLeft)
    {
        if (topRight) img.Fill(new PixelRect(img.Width - 18, 0, 18, 12), 230, 230, 230);
        if (bottomRight) img.Fill(new PixelRect(img.Width - 16, img.Height - 12, 16, 12), 230, 230, 230);
        if (bottomLeft) img.Fill(new PixelRect(0, img.Height - 12, 14, 12), 40, 180, 80);
    }

    private static byte[] EncodePng(RgbImage src) => IconImageCodec.EncodePng(src);

    private static MemoryIconSource MemoryIcons(params CatalogItem[] items)
    {
        var src = new MemoryIconSource();
        foreach (var it in items)
        {
            if (it.Types.Contains("ammo")) src.Add(it, it.Id == M995.Id ? TippedBullet(20, 20, 20) : it.Id == M855.Id ? TippedBullet(40, 160, 50) : it.Id == Hp.Id ? SilverBullet() : BrassBullet());
            else src.Add(it, RifleIcon());
        }
        return src;
    }

    private sealed class MemoryIconSource : IItemIconSource
    {
        private readonly Dictionary<string, RgbImage> _map = new(StringComparer.Ordinal);
        public void Add(CatalogItem item, RgbImage icon) => _map[item.Id] = icon;
        public Task<RgbImage?> GetAsync(CatalogItem item, CancellationToken ct = default)
            => Task.FromResult(_map.TryGetValue(item.Id, out var img) ? img : null);
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly byte[] _body;
        public int Hits;
        public ScriptedHandler(byte[] body) => _body = body;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Hits);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_body) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") } },
            });
        }
    }

    private sealed class FailHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }
}
