using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Quests;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class MapFamilyTests
{
    [Theory]
    [InlineData("factory", "factory")]
    [InlineData("night-factory", "factory")]
    [InlineData("infected-factory", "factory")]
    [InlineData("ground-zero", "ground-zero")]
    [InlineData("ground-zero-21", "ground-zero")]
    [InlineData("ground-zero-tutorial", "ground-zero")]
    [InlineData("woods", "woods")]
    [InlineData("customs", "customs")]
    public void GroupKey_clusters_factory_and_ground_zero_variants(string name, string group) =>
        Assert.Equal(group, MapFamily.GroupKey(name));

    [Fact]
    public void Factory_drawing_includes_day_and_night_map_ids()
    {
        var feed = Fx.Maps;
        var defs = MapDataService.LoadFallbackDefinitions();
        var factory = MapDefinitionParser.Resolve(defs, "factory")!;
        var night = MapDefinitionParser.Resolve(defs, "night-factory")!;
        Assert.Equal(factory.Key, night.Key);
        var fromFactory = MapFamily.IdsOnDrawing(feed, defs, factory);
        var fromNight = MapFamily.IdsOnDrawing(feed, defs, night);
        var day = feed.ByNormalizedName("factory")!;
        var nf = feed.ByNormalizedName("night-factory")!;
        Assert.Contains(day.Id, fromFactory);
        Assert.Contains(nf.Id, fromFactory);
        Assert.Equal(fromFactory.OrderBy(x => x), fromNight.OrderBy(x => x));
    }

    [Fact]
    public void SelectActiveOnMap_pins_active_quests_that_touch_the_drawing()
    {
        var feed = Fx.Tasks();
        var maps = Fx.Maps;
        var defs = MapDataService.LoadFallbackDefinitions();
        var factory = MapDefinitionParser.Resolve(defs, "factory")!;
        var ids = MapFamily.IdsOnDrawing(maps, defs, factory);
        var p = new ModeProgress();
        var touching = feed.Tasks.Where(t => QuestLogic.TouchesMap(t, ids)).Take(3).ToList();
        Assert.True(touching.Count >= 1);
        foreach (var t in touching) p.Set(t.Id, QuestState.Active);
        p.Pinned.Clear(); // user (or a bug) left Active quests unpinned
        int n = QuestPins.SelectActiveOnMap(feed, p, ids);
        Assert.Equal(touching.Count, n);
        foreach (var t in touching) Assert.Contains(t.Id, p.Pinned);
    }
}
