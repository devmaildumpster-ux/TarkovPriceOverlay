using System.Text.Json;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Loot;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class LootFinderTests
{
    private static readonly LootSuggestion Ledx = new("item-ledx", "LEDX Skin Transilluminator", "LEDX");
    private static readonly LootSuggestion Jacket = new("type-jacket", "Jacket", "Jacket");
    private static readonly LootSuggestion Zb = new("item-zb014", "ZB-014 key", "ZB-014");
    private static readonly LootSuggestion Marked = new("item-marked", "Marked key", "Marked");
    private static readonly IReadOnlyList<LootSuggestion> Catalog = new[] { Ledx, Jacket, Zb, Marked, new("item-other", "Something else", "SE") };

    private static MapFeed Feed()
    {
        using var doc = Fx.Doc("maps_loot_sample.json");
        return MapFeed.Parse(doc, null, "regular", DateTimeOffset.UtcNow);
    }

    [Fact]
    public void Parse_reads_loose_spawns_container_types_and_locks_including_nested_ids()
    {
        var feed = Feed();
        Assert.True(MapFeed.CurrentSchema >= 2);
        var woods = feed.ByNormalizedName("woods")!;
        Assert.Equal(2, woods.LootLoose.Count);
        Assert.Contains("item-ledx", woods.LootLoose[0].ItemIds);
        Assert.Single(woods.LootContainers);
        Assert.Equal("type-jacket", woods.LootContainers[0].TypeId);
        Assert.Equal("item-zb014", woods.Locks[0].KeyId);
        var customs = feed.ByNormalizedName("customs")!;
        Assert.Equal("type-jacket", customs.LootContainers[0].TypeId);
        Assert.Equal("item-marked", customs.Locks[0].KeyId);
    }

    [Fact]
    public void Ledx_marks_loose_spawns_only_not_every_jacket()
    {
        var r = LootFinder.Search(Feed(), "LEDX", "woods", Catalog);
        Assert.Equal("item-ledx", r.ItemId);
        Assert.Equal(2, r.OnThisMap.Count);
        Assert.All(r.OnThisMap, h => Assert.Equal(LootKind.LooseSpawn, h.Kind));
        Assert.Contains("not a guaranteed", r.OnThisMap[0].Detail, StringComparison.OrdinalIgnoreCase);
        var customs = Assert.Single(r.OtherMaps);
        Assert.Equal("Customs", customs.MapName);
        Assert.Equal(1, customs.Loose);
        Assert.Equal(0, customs.Containers);
        Assert.Contains("possible loose spawn", r.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Customs", r.Summary);
    }

    [Fact]
    public void Key_search_marks_the_lock_it_opens()
    {
        var r = LootFinder.Search(Feed(), "ZB-014", "woods", Catalog);
        var hit = Assert.Single(r.OnThisMap);
        Assert.Equal(LootKind.LockedByKey, hit.Kind);
        Assert.Contains("ZB-014", hit.Detail);
    }

    [Fact]
    public void Jacket_search_marks_container_type_locations_and_says_so()
    {
        var r = LootFinder.Search(Feed(), "Jacket", "woods", Catalog);
        var hit = Assert.Single(r.OnThisMap);
        Assert.Equal(LootKind.ContainerType, hit.Kind);
        Assert.Contains("not a loot table", hit.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(r.OtherMaps, s => s.MapName == "Customs" && s.Containers == 1);
    }

    [Fact]
    public void Missing_on_this_map_lists_other_maps()
    {
        var r = LootFinder.Search(Feed(), "Marked", "woods", Catalog);
        Assert.Empty(r.OnThisMap);
        Assert.Contains("none on this map", r.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Customs", r.Summary);
    }

    [Fact]
    public void Unknown_name_explains_the_miss()
    {
        var r = LootFinder.Search(Feed(), "blorple-item", "woods", Catalog);
        Assert.Empty(r.OnThisMap);
        Assert.Contains("No item or container type matched", r.Summary);
    }

    [Fact]
    public void Suggest_and_resolve_prefer_exact_short_names()
    {
        Assert.Equal("item-ledx", LootFinder.Resolve("LEDX", Catalog)?.Id);
        var s = LootFinder.Suggest("LED", Catalog);
        Assert.Contains(s, x => x.Id == "item-ledx");
    }
}
