using System.Text.Json;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Detection;
using TarkovOverlay.Core.Geometry;
using TarkovOverlay.Core.Matching;
using TarkovOverlay.Core.Presentation;
using TarkovOverlay.Tests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace TarkovOverlay.Tests;

/// <summary>
/// v1.7.0 reports: no overlay card for "Rus Post car key" and "Store safe key" inside a 4×4 Docs case.
/// These tests pin the catalog, matcher, card builder and 1-line tooltip detection for those items.
/// </summary>
public class DocsCaseKeyHoverTests
{
    private readonly ITestOutputHelper _out;
    public DocsCaseKeyHoverTests(ITestOutputHelper o) => _out = o;

    public const string RusPostId = "68e63b56ad8cba49190ea529";
    public const string StoreSafeId = "5a0f075686f7745bcc42ee12";

    private static CatalogItem Require(CatalogSnapshot snap, string id)
    {
        Assert.True(snap.Items.TryGetValue(id, out var it), "item " + id + " missing from " + snap.ModeId);
        return it;
    }

    [Theory]
    [InlineData("pve")]
    [InlineData("regular")]
    public void Live_fixture_catalog_has_both_keys(string mode)
    {
        var snap = mode == "pve" ? LiveCatalog.Pve : LiveCatalog.Regular;
        var rus = Require(snap, RusPostId);
        Assert.Equal("Rus Post car key", rus.Name);
        Assert.Equal("Rus Post", rus.ShortName);
        Assert.Equal("rus-post-car-key", rus.NormalizedName);
        Assert.Contains("keys", rus.Types);
        Assert.Equal(1, rus.Width);
        Assert.Equal(1, rus.Height);
        Assert.Equal(ItemStatsKind.Key, rus.Stats!.Kind);
        Assert.Equal(20, rus.Stats.Uses);

        var store = Require(snap, StoreSafeId);
        Assert.Equal("Store safe key", store.Name);
        Assert.Equal("Safe", store.ShortName);
        Assert.Equal("store-safe-key", store.NormalizedName);
        Assert.Contains("keys", store.Types);
        Assert.Equal(ItemStatsKind.Key, store.Stats!.Kind);
        Assert.Equal(40, store.Stats.Uses);
    }

    [Theory]
    [InlineData("Rus Post car key", RusPostId)]
    [InlineData("Store safe key", StoreSafeId)]
    public void Matcher_verifies_exact_tooltip_text(string text, string id)
    {
        var m = LiveCatalog.RegularContext.Items.Match(text);
        Assert.Equal(MatchKind.Verified, m.Kind);
        Assert.Equal(id, m.Single!.Id);
        var pve = LiveCatalog.Pve.Items; // index via context
        var m2 = new ItemIndex(LiveCatalog.Pve.Items.Values).Match(text);
        Assert.Equal(MatchKind.Verified, m2.Kind);
        Assert.Equal(id, m2.Single!.Id);
    }

    [Fact]
    public void Matcher_icon_short_names_still_offer_a_card()
    {
        var idx = LiveCatalog.RegularContext.Items;
        var rus = idx.Match("Rus Post");
        Assert.True(rus.Kind is MatchKind.PossibleStrong or MatchKind.Several, rus.Kind.ToString());
        Assert.Contains(rus.Items, i => i.Id == RusPostId);

        var safe = idx.Match("Safe");
        Assert.Equal(MatchKind.Several, safe.Kind);
        Assert.Contains(safe.Items, i => i.Id == StoreSafeId);
        // a shared short name must still produce a card in auto mode (not MatchKind.None)
        Assert.NotEqual(MatchKind.None, safe.Kind);
    }

    [Fact]
    public void CardBuilder_full_card_for_both_keys_does_not_throw_and_includes_key_row()
    {
        var ctx = LiveCatalog.RegularContext;
        // KeyDoors present (map data loaded) and absent (map data not yet loaded).
        foreach (var doors in new Func<string, IReadOnlyList<string>>?[]
                 {
                     null,
                     _ => Array.Empty<string>(),
                     id => id == StoreSafeId ? new[] { "Customs (door)" } : Array.Empty<string>(),
                 })
        {
            var b = new CardBuilder(ctx, null, () => LiveCatalog.FetchedAt, new CardOptions { KeyDoors = doors });
            foreach (var id in new[] { RusPostId, StoreSafeId })
            {
                var item = ctx.Snapshot.Items[id];
                var card = b.Full(item, compact: true);
                Assert.Equal(CardKind.Full, card.Kind);
                Assert.Equal(item.Name, card.Title);
                Assert.Contains(card.Rows, r => r.Label == "Key");
                var keyRow = card.Rows.First(r => r.Label == "Key");
                if (id == RusPostId) Assert.Equal("20 uses", keyRow.Value);
                else Assert.Equal("40 uses", keyRow.Value);
            }
        }
    }

    [Fact]
    public void QuestsNeedingKey_tolerates_old_cache_quests_with_null_KeyIds()
    {
        var q = JsonSerializer.Deserialize<QuestInfo>("""{"Id":"q","Name":"Q","TraderId":null,"MinPlayerLevel":null,"PrerequisiteTaskIds":[],"HandIns":[],"KappaRequired":false}""")!;
        // Property missing from a pre-1.7.0 cache: must not be null or card building throws.
        Assert.NotNull(q.KeyIds);
        var item = LiveCatalog.Regular.Items[StoreSafeId];
        var snap = new CatalogSnapshot { ModeId = "regular", FetchedAt = DateTimeOffset.UtcNow, Items = new() { [item.Id] = item }, Quests = new() { q } };
        var b = new CardBuilder(new CatalogContext(snap, () => snap.FetchedAt), null, () => snap.FetchedAt);
        var card = b.Full(item, compact: true);
        Assert.Equal(CardKind.Full, card.Kind);
    }

    [Theory]
    [InlineData("Rus Post car key")]
    [InlineData("Store safe key")]
    public void One_line_key_tooltip_over_empty_background_is_found(string title)
    {
        var scene = new SyntheticScene(820, 480, 1.0, seed: 21, inventory: false);
        int cx = 300, cy = 240;
        var tip = DrawSizedTooltip(scene, cx + 14, cy - 48, title, 170, 42);
        Assert.Equal(170, tip.Width);
        Assert.Equal(42, tip.Height);
        var r = TooltipDetector.Detect(scene.Image, cx, cy, 1.0, wideRetry: false);
        Assert.Equal(DetectionStatus.Found, r.Status);
        Assert.Equal(tip, r.Best!.Interior);
    }

    [Theory]
    [InlineData("Rus Post car key", "Rus Post", "20/20")]
    [InlineData("Store safe key", "Safe", "40/40")]
    public void One_line_key_tooltip_overlapping_a_docs_case_grid_is_found(string title, string shortName, string uses)
    {
        // 4×4 Docs case (64 px cells) with a 1-line name tooltip overlapping the grid, as in the v1.7.0 reports.
        var scene = new SyntheticScene(820, 480, 1.0, seed: 22, inventory: false);
        scene.Image.Fill(new PixelRect(0, 0, 820, 480), 28, 28, 28);
        int caseX = 80, caseY = 80, pitch = 64, n = 4;
        // Window chrome / title bar ("Docs") — must not be preferred over the item tooltip.
        var chrome = new PixelRect(caseX, caseY - 28, pitch * n + 8, 28);
        scene.Image.Fill(chrome.Inflate(1), 118, 120, 118);
        scene.Image.Fill(chrome, 9, 10, 10);
        scene.DrawText(chrome.X + 8, chrome.Y + 8, "Docs", 2, 220);
        // 4×4 dark cells with grey grid, short names and use counts like key icons.
        for (int row = 0; row < n; row++)
            for (int col = 0; col < n; col++)
            {
                var cell = new PixelRect(caseX + col * pitch, caseY + row * pitch, pitch, pitch);
                scene.Image.Fill(cell, 12, 12, 12);
                scene.DrawText(cell.X + 4, cell.Y + 4, shortName, 1, 230);
                scene.DrawText(cell.X + 4, cell.Bottom - 12, uses, 1, 220);
            }
        for (int i = 0; i <= n; i++)
        {
            int x = caseX + i * pitch, y = caseY + i * pitch;
            for (int yy = caseY; yy <= caseY + n * pitch; yy++) scene.Image.Set(x, yy, 70, 72, 70);
            for (int xx = caseX; xx <= caseX + n * pitch; xx++) scene.Image.Set(xx, y, 70, 72, 70);
        }

        // Hover the bottom-left cell; tooltip sits above-right, overlapping the grid (~170×42).
        int cx = caseX + pitch / 2, cy = caseY + (n - 1) * pitch + pitch / 2;
        var tip = DrawSizedTooltip(scene, cx + 18, cy - 50, title, 170, 42);
        // Tooltip must overlap the grid, as in the screenshots.
        Assert.True(tip.X < caseX + n * pitch && tip.Y < caseY + n * pitch);

        var r = TooltipDetector.Detect(scene.Image, cx, cy, 1.0, wideRetry: false);
        _out.WriteLine($"status={r.Status} best={(r.Best == null ? "-" : $"{r.Best.Interior} score={r.Best.Score} {r.Best.Reason}")} considered={r.Considered.Count}");
        foreach (var c in r.Considered.OrderByDescending(c => c.Score).Take(8))
            _out.WriteLine($"  {(c.Accepted ? "OK" : "no")} {c.Interior} {c.Reason} score={c.Score}");
        Assert.Equal(DetectionStatus.Found, r.Status);
        Assert.Equal(tip, r.Best!.Interior);
    }

    [Fact]
    public void Store_safe_key_tooltip_extending_past_the_docs_window_is_found()
    {
        var scene = new SyntheticScene(820, 480, 1.0, seed: 23, inventory: false);
        scene.Image.Fill(new PixelRect(0, 0, 820, 480), 40, 42, 40); // blurred stash behind
        int caseX = 200, caseY = 80, pitch = 64, n = 4;
        for (int row = 0; row < n; row++)
            for (int col = 0; col < n; col++)
                scene.Image.Fill(new PixelRect(caseX + col * pitch, caseY + row * pitch, pitch, pitch), 12, 12, 12);
        for (int i = 0; i <= n; i++)
        {
            int x = caseX + i * pitch, y = caseY + i * pitch;
            for (int yy = caseY; yy <= caseY + n * pitch; yy++) scene.Image.Set(x, yy, 70, 72, 70);
            for (int xx = caseX; xx <= caseX + n * pitch; xx++) scene.Image.Set(xx, y, 70, 72, 70);
        }
        // Row 3, col 4 (right edge of the case). Tooltip overlaps the right border and extends outside.
        int cx = caseX + 3 * pitch + pitch / 2, cy = caseY + 2 * pitch + pitch / 2;
        var tip = DrawSizedTooltip(scene, caseX + n * pitch - 20, cy - 48, "Store safe key", 180, 44);
        Assert.True(tip.Right > caseX + n * pitch);

        var r = TooltipDetector.Detect(scene.Image, cx, cy, 1.0, wideRetry: false);
        _out.WriteLine($"status={r.Status} best={(r.Best == null ? "-" : $"{r.Best.Interior} {r.Best.Reason}")} n={r.Considered.Count}");
        foreach (var c in r.Considered.OrderByDescending(c => c.Score).Take(8))
            _out.WriteLine($"  {(c.Accepted ? "OK" : "no")} {c.Interior} {c.Reason}");
        Assert.Equal(DetectionStatus.Found, r.Status);
        Assert.Equal(tip, r.Best!.Interior);
    }

    /// <summary>A Tarkov-like 1-line tooltip with an exact interior size (grey 1 px frame, near-black fill, light-grey title).</summary>
    private static PixelRect DrawSizedTooltip(SyntheticScene scene, int x, int y, string title, int width, int height, byte textLum = 210)
    {
        var interior = new PixelRect(x, y, width, height);
        scene.Image.Fill(interior.Inflate(1), 118, 120, 118);
        scene.Image.Fill(interior, 8, 8, 8);
        int textW = scene.TextWidth(title, 2);
        int textH = scene.TextHeight(2);
        int tx = x + Math.Max(6, (width - textW) / 2);
        int ty = y + Math.Max(6, (height - textH) / 2);
        scene.DrawText(tx, ty, title, 2, textLum);
        return interior;
    }
}
