using TarkovOverlay.Maps.Danger;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class BossAreaTests
{
    internal static MapFeed Feed()
    {
        using var doc = Fx.Doc("maps_danger_sample.json");
        using var en = Doc("maps_danger_en_sample.json");
        return MapFeed.Parse(doc, en, "regular", DateTimeOffset.UtcNow);
    }

    private static System.Text.Json.JsonDocument Doc(string n) => Fx.Doc(n);
    private static MapInfo Port => Feed().ByNormalizedName("sample-port")!;

    [Fact]
    public void Schema_is_bumped_so_old_caches_refetch_bosses()
    {
        Assert.True(MapFeed.CurrentSchema >= 3);
        Assert.Equal(MapFeed.CurrentSchema, new MapFeed().Schema);
    }

    [Fact]
    public void Parse_reads_bosses_with_translated_names_chances_and_escorts()
    {
        var m = Port;
        var reshala = m.Bosses.Single(b => b.MobId == "bossBully");
        Assert.Equal("Reshala", reshala.Name);
        Assert.Equal(0.4, reshala.SpawnChance, 3);
        Assert.Equal(3, reshala.Areas.Count);
        Assert.Equal("Fortress", reshala.Areas[0].Name);
        Assert.Equal(0.5, reshala.Areas[0].Chance, 3);
        var guard = Assert.Single(reshala.Escorts);
        Assert.Equal("Reshala Guard", guard.Name);
        Assert.Equal((2, 4), (guard.MinCount, guard.MaxCount));
    }

    [Fact]
    public void Area_without_positions_borrows_boss_spawn_points_of_the_same_zone()
    {
        var dorms = Port.Bosses.Single(b => b.MobId == "bossBully").Areas.Single(a => a.Key == "ZoneDorms");
        Assert.Equal("Dorms", dorms.Name);
        Assert.Equal(2, dorms.Positions.Count);
    }

    [Fact]
    public void Untranslated_groups_get_readable_names()
    {
        Assert.Equal("Raiders", Port.Bosses.First(b => b.MobId == "PmcBot").Name);
        Assert.Equal("Rogues", BossAreas.FallbackName("exUsecFree"));
        Assert.Equal("Glukhar scout", BossAreas.FallbackName("followerGluharScout"));
        Assert.Equal("Wedge Lab Guard", BossAreas.FallbackName("followerWedgeLabGuard"));
        Assert.Equal("Some New Boss", BossAreas.FallbackName("bossSomeNewBoss"));
    }

    [Theory]
    [InlineData("bossKilla", DangerKind.Boss)]
    [InlineData("sectantPriest", DangerKind.Boss)]
    [InlineData("infectedTagilla", DangerKind.Boss)]
    [InlineData("PmcBot", DangerKind.Group)]
    [InlineData("exUsecFree", DangerKind.Group)]
    [InlineData("blackDivision", DangerKind.Group)]
    [InlineData("vsRFSniper", DangerKind.Sniper)]
    public void Classify_sorts_mobs_into_layers(string mob, DangerKind kind) => Assert.Equal(kind, BossAreas.Classify(mob));

    [Theory]
    [InlineData("pmcUSEC")]
    [InlineData("pmcBEAR")]
    [InlineData("infectedAssault")]
    [InlineData("bossTest")]
    [InlineData("assault")]
    public void Ordinary_pmcs_scavs_and_test_bots_are_not_drawn(string mob) => Assert.Null(BossAreas.Classify(mob));

    [Fact]
    public void Snipers_are_ai_scav_sniper_spawns_plus_sniper_bosses_not_player_sniper_starts()
    {
        var s = Port.Snipers;
        Assert.Equal(3, s.Count); // two tower points + the VSRF sniper; the player "sniper" start is skipped
        Assert.DoesNotContain(s, x => x.Position.X == 900);
        Assert.Contains(s, x => x.Zone == "ZoneRoof");
    }

    [Fact]
    public void Terminal_gets_the_static_sniper_spots()
    {
        var t = Feed().ByNormalizedName("terminal")!;
        Assert.Equal(4, t.Snipers.Count);
        Assert.Contains(t.Snipers, x => x.Zone == "Top left");
    }

    [Fact]
    public void Build_clusters_a_zone_and_merges_bosses_sharing_it()
    {
        var spots = BossAreas.Build(Port, bosses: true, snipers: false);
        var fort = spots.Where(s => s.Zone == "ZoneFort").ToList();
        Assert.Equal(2, fort.Count); // (100,100)+(110,105)+(101,99) together, (200,200) on its own
        var main = fort.Single(f => f.Points == 3);
        Assert.Equal(DangerKind.Boss, main.Kind);
        Assert.Equal(new[] { "Reshala", "Cultist Priest", "Raiders" }, main.Entries.Select(e => e.Name).ToArray());
        Assert.DoesNotContain(spots, s => s.Zone == "ZoneStart"); // PMC spawns are not danger areas
        Assert.All(spots, s => Assert.NotEqual(DangerKind.Sniper, s.Kind));
    }

    [Fact]
    public void Raider_waves_of_the_same_group_merge_into_one_line()
    {
        var main = BossAreas.Build(Port, true, false).Single(s => s.Zone == "ZoneFort" && s.Points == 3);
        var raiders = main.Entries.Single(e => e.Name == "Raiders");
        Assert.Equal(2, raiders.Waves);
        Assert.Equal(0.3, raiders.MinMapChance, 3);
        Assert.Equal(0.8, raiders.MaxMapChance, 3);
        var text = BossAreas.Describe(main);
        Assert.Contains("Raiders: 30%–80% per wave (2 waves)", text);
        Assert.Contains("~10 min into the raid", text);
        Assert.Contains("switch / lever", text);
    }

    [Fact]
    public void Describe_lists_chance_area_chance_window_and_escorts()
    {
        var main = BossAreas.Build(Port, true, false).Single(s => s.Zone == "ZoneFort" && s.Points == 3);
        var text = BossAreas.Describe(main, BossAreas.Roaming(Port));
        Assert.Contains("Reshala: 40% per raid · 50% here if spawned", text);
        Assert.Contains("with Reshala Guard ×2–4", text);
        Assert.Contains("Cultist Priest: 20% per raid", text);
        Assert.Contains(BossAreas.CultistWindow, text);
        Assert.Contains("Also on this map (no fixed area): Partisan 25%", text);
    }

    [Fact]
    public void Areas_without_any_position_are_named_in_the_hover_not_invented()
    {
        var main = BossAreas.Build(Port, true, false).Single(s => s.Zone == "ZoneFort" && s.Points == 3);
        var reshala = main.Entries.Single(e => e.Name == "Reshala");
        Assert.Equal(new[] { "ZoneGas 25%" }, reshala.UnplacedAreas);
        Assert.Contains("also ZoneGas 25% (no map position in tarkov.dev)", BossAreas.Describe(main));
        Assert.DoesNotContain(BossAreas.Build(Port, true, false), s => s.Zone == "ZoneGas");
    }

    [Fact]
    public void Partisan_without_an_area_is_roaming_not_a_marker()
    {
        var roam = BossAreas.Roaming(Port);
        Assert.Equal("Partisan", Assert.Single(roam).Name);
        Assert.DoesNotContain(BossAreas.Build(Port, true, true), s => s.Entries.Any(e => e.MobId == "bossPartisan"));
    }

    [Fact]
    public void Build_snipers_only_clusters_close_points()
    {
        var spots = BossAreas.Build(Port, bosses: false, snipers: true);
        Assert.Equal(2, spots.Count); // tower pair merged, roof alone
        Assert.All(spots, s => Assert.Equal(DangerKind.Sniper, s.Kind));
        var tower = spots.Single(s => s.Points == 2);
        Assert.Equal("Snipe Tower", tower.AreaName);
        Assert.Contains("AI sniper scav spawn (2 points here)", BossAreas.Describe(tower));
    }

    [Fact]
    public void Both_off_builds_nothing() => Assert.Empty(BossAreas.Build(Port, false, false));

    [Theory]
    [InlineData(1.0, "100%")]
    [InlineData(0.333, "33%")]
    [InlineData(0.004, "<1%")]
    [InlineData(0.0, "0%")]
    public void Percent_formats(double p, string s) => Assert.Equal(s, BossAreas.Percent(p));

    [Fact]
    public void When_reports_random_time_and_trigger_only_spawns()
    {
        var b = new BossSpawnInfo("bossKnight", "Knight", 0.3, Array.Empty<BossSpawnArea>(), Array.Empty<BossEscortInfo>(), -1, true, null);
        Assert.Equal("random time during the raid", BossAreas.When(b));
        Assert.Equal("event / trigger spawn only", BossAreas.When(b with { SpawnTime = 9999, SpawnTimeRandom = false }));
        Assert.Null(BossAreas.When(b with { SpawnTimeRandom = false }));
    }

    [Fact]
    public void Old_cached_feed_without_bosses_still_deserializes_with_empty_lists()
    {
        var json = """{"Schema":2,"ModeId":"regular","Maps":[{"Id":"m","Name":"M","NormalizedName":"m","NameId":null,"ScenePath":null,"Extracts":[],"Transits":[],"Switches":[],"Locks":[{"KeyId":"k","Position":{"X":1,"Y":2,"Z":3},"Name":null}]}]}""";
        var f = System.Text.Json.JsonSerializer.Deserialize<MapFeed>(json)!;
        Assert.Empty(f.Maps[0].Bosses);
        Assert.Empty(f.Maps[0].Snipers);
        Assert.Null(f.Maps[0].Locks[0].LockType);
        Assert.Empty(f.ContainerNames);
    }

    [Fact]
    public void Feed_round_trips_through_the_cache_serializer()
    {
        var f = Feed();
        var back = System.Text.Json.JsonSerializer.Deserialize<MapFeed>(System.Text.Json.JsonSerializer.Serialize(f))!;
        var m = back.ByNormalizedName("sample-port")!;
        Assert.Equal(Port.Bosses.Count, m.Bosses.Count);
        Assert.Equal("Reshala Guard", m.Bosses[0].Escorts[0].Name);
        Assert.Equal(3, m.Snipers.Count);
        Assert.Equal("Safe", back.ContainerNames["type-safe"]);
        Assert.True(m.Locks[1].NeedsPower);
    }

    [Fact]
    public void Bosses_and_snipers_toggles_are_off_by_default_and_saved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tpo-danger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "map-settings.json");
            var store = new TarkovOverlay.Maps.Settings.MapSettingsStore(file);
            Assert.False(store.Settings.ShowBosses);
            Assert.False(store.Settings.ShowSnipers);
            store.Settings.ShowBosses = true;
            store.Save();
            var again = new TarkovOverlay.Maps.Settings.MapSettingsStore(file).Settings;
            Assert.True(again.ShowBosses);
            Assert.False(again.ShowSnipers);
        }
        finally { Directory.Delete(dir, true); }
    }
}
