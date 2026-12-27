using System.Text.Json;
using TarkovOverlay.Core;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Maps.Danger;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Docs;
using TarkovOverlay.Maps.Extracts;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Logs;
using TarkovOverlay.Maps.Settings;
using TarkovOverlay.Maps.Wiki;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class Patch140MapTests
{
    private const string MapJson = """
    {"data":{"maps":{
      "w":{"id":"w","name":"Woods","normalizedName":"woods","nameId":"Woods","scenePath":"maps/woods_preset.bundle",
        "extracts":[{"id":"e1","name":"Bridge V-Ex","faction":"pmc","position":{"x":1,"y":0,"z":2}}],
        "transits":[
          {"id":"t1","description":"tr_woods_eol_01_DESC","map":"6abfb97d7cf98258c40ebf11","position":{"x":3,"y":0,"z":4}},
          {"id":"t2","description":"tr_woods_eol_02_DESC","map":"6abfb97d7cf98258c40ebf11","position":{"x":5,"y":0,"z":6}}],
        "bosses":[
          {"mob":"untarPatrolman","spawnChance":1,"spawnLocations":[{"spawnKey":"ZoneA","chance":1,"positions":[{"x":10,"y":0,"z":10}]}]},
          {"mob":"untarQRF","spawnChance":1,"spawnLocations":[{"spawnKey":"ZoneB","chance":1,"positions":[{"x":100,"y":0,"z":10}]}]},
          {"mob":"untarSecurity","spawnChance":1,"spawnLocations":[{"spawnKey":"ZoneC","chance":1,"positions":[{"x":200,"y":0,"z":10}]}]},
          {"mob":"untarSniper","spawnChance":1,"spawnLocations":[{"spawnKey":"ZoneD","chance":1,"positions":[{"x":300,"y":0,"z":10}]}]}
        ]},
      "eol":{"id":"6abfb97d7cf98258c40ebf11","name":"End of the Line","normalizedName":"end-of-the-line","nameId":"End_of_line","scenePath":"maps/end_of_line_preset.bundle"}
    }}}
    """;

    private static MapFeed Feed(string mode = "regular", string? translations = null)
    {
        using var m = JsonDocument.Parse(MapJson);
        using var en = translations == null ? null : JsonDocument.Parse(translations);
        return MapFeed.Parse(m, en, mode, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void End_of_the_line_is_recognized_by_location_and_scene()
    {
        Assert.Equal("end-of-the-line", MapIds.FromLocation("End_of_line"));
        Assert.Equal("end-of-the-line", MapIds.FromScene("maps/end_of_line_preset.bundle", null));
        Assert.Equal("maps/end_of_line_preset.bundle", MapIds.SceneFor("end-of-the-line"));
        var r = new RaidTracker();
        r.Apply(new LogEvent(LogEventKind.MapLoading, null, "maps/end_of_line_preset.bundle"));
        Assert.Equal("end-of-the-line", r.Map);
        r.Apply(new LogEvent(LogEventKind.MapLoaded, null, "End_of_line", "ABC123"));
        Assert.Equal("end-of-the-line", r.Map);
        Assert.Null(r.UnknownLocation);
    }

    [Fact]
    public void Unrecognized_location_clears_the_previous_map()
    {
        var r = new RaidTracker();
        r.Apply(new LogEvent(LogEventKind.MapLoaded, null, "bigmap"));
        Assert.Equal("customs", r.Map);
        Assert.True(r.Apply(new LogEvent(LogEventKind.MapLoaded, null, "brand_new_place")));
        Assert.Null(r.Map);
        Assert.Equal("brand_new_place", r.UnknownLocation);
        Assert.Equal("brand_new_place", r.Snapshot.UnknownLocation);

        r.Apply(new LogEvent(LogEventKind.MapLoaded, null, "Woods"));
        Assert.Equal("woods", r.Map);
        Assert.Null(r.UnknownLocation);

        r.Apply(new LogEvent(LogEventKind.MapLoading, null, "maps/brand_new_preset.bundle"));
        Assert.Null(r.Map);
        Assert.Equal("maps/brand_new_preset.bundle", r.UnknownLocation);
        Assert.False(r.RetryUnknownLocation());
    }

    [Fact]
    public void Dropdown_combines_live_and_bundled_maps_without_duplicates()
    {
        var fallback = MapDataService.LoadFallbackDefinitions();
        var live = new[]
        {
            new MapDefinition { Key = "customs", GroupName = "customs", Bounds = new IReadOnlyList<double>[] { new double[] { 0, 0 }, new double[] { 1, 1 } } },
            new MapDefinition { Key = "future-map", GroupName = "future-map", AltMaps = new[] { "future-map-night", "infected-future" },
                Bounds = new IReadOnlyList<double>[] { new double[] { 0, 0 }, new double[] { 1, 1 } } },
        };
        var choices = MapChoices.Build(live, fallback, Feed());
        Assert.Contains("future-map", choices);
        Assert.Contains("future-map-night", choices);
        Assert.Contains("woods", choices);
        Assert.Contains("end-of-the-line", choices);
        Assert.DoesNotContain("infected-future", choices);
        Assert.Equal(choices.Count, choices.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("end-of-the-line", MapChoices.Build(null, fallback));
    }

    [Fact]
    public void Untar_units_are_shown_and_snipers_use_the_sniper_layer()
    {
        var woods = Feed("pvp-season").ByNormalizedName("woods")!;
        foreach (var mob in new[] { "untarPatrolman", "untarQRF", "untarSecurity" })
            Assert.Equal(DangerKind.Group, BossAreas.Classify(mob));
        Assert.Equal(DangerKind.Sniper, BossAreas.Classify("untarSniper"));
        var spots = BossAreas.Build(woods, bosses: true, snipers: true);
        Assert.Equal(3, spots.Count(s => s.Kind == DangerKind.Group));
        var sniper = Assert.Single(spots, s => s.Kind == DangerKind.Sniper);
        Assert.Equal("untarSniper", Assert.Single(sniper.Entries).MobId);
        Assert.Contains("UNTAR Sniper", BossAreas.Describe(sniper));
    }

    [Fact]
    public void Vehicle_extracts_and_transits_use_the_right_labels()
    {
        var regular = ExtractFilter.For(Feed("regular").ByNormalizedName("woods")!, null);
        var seasonal = ExtractFilter.For(Feed("pvp-season").ByNormalizedName("woods")!, null);
        Assert.Contains("Paid vehicle extract (roubles), one group per raid.", regular.Single(e => e.Id == "e1").Notes);
        Assert.Contains("Paid vehicle extract (euros), one group per raid.", seasonal.Single(e => e.Id == "e1").Notes);
        Assert.All(regular.Where(e => e.Kind == ExtractKind.Transit), e => Assert.Equal("Transit to End of the Line", e.Name));
        Assert.Equal(2, regular.Count(e => e.Kind == ExtractKind.Transit));

        var translated = Feed("regular", """{"data":{"tr_woods_eol_01_DESC":"Transit to the railway"}}""");
        Assert.Equal("Transit to the railway", translated.ByNormalizedName("woods")!.Transits[0].Description);
    }

    private const string Docs = """
        const MAPS=[{"id":"woods","name":"Woods","markers":[{"title":"Old spot","x":10,"y":20,"category":"Financial Doc","markerId":"old"}]}];
        const SEASON_2_MAPS=[{"id":"woods","name":"Woods","markers":[{"title":"New spot","x":30,"y":40,"category":"Financial Doc","markerId":"new"}]}];
        """;

    private static MapInfo DocMap(bool season2)
    {
        var loose = new List<LootLooseSpot> { new(new[] { DocumentKinds.Info(DocKind.Financial).ItemId }, new Vec3(1, 0, 1)) };
        if (season2) loose.Add(new LootLooseSpot(new[] { "6aede7f3179ad57c2e08dc67" }, new Vec3(50, 0, 50)));
        return new MapInfo("w", "Woods", "woods", "Woods", null, Array.Empty<ExtractInfo>(), Array.Empty<TransitInfo>(), Array.Empty<SwitchInfo>())
        { LootLoose = loose };
    }

    [Fact]
    public void Season_2_document_ids_are_recognized()
    {
        var ids = new Dictionary<DocKind, string>
        {
            [DocKind.Financial] = "6aede7f3179ad57c2e08dc67", [DocKind.Pmc] = "6aede7f459cabf487f9259ad",
            [DocKind.Project] = "6aede7f52510c33996f99bd6", [DocKind.Blueprints] = "6aede7f6c40bc141ae6e05f8",
            [DocKind.Test] = "6aede7f7493dd60fdd6aec84", [DocKind.User] = "6aede7f80d6d8715ffecbd7d",
            [DocKind.Medical] = "6aede7f95a386fe500765966", [DocKind.Technical] = "6aede7fa93dc8cb89cdfb5df",
        };
        Assert.Equal(8, DocumentKinds.Season2.Count);
        foreach (var (kind, id) in ids)
        {
            Assert.Equal(kind, DocumentKinds.ForItem(id)!.Kind);
            Assert.Equal(2, DocumentKinds.SeasonOf(id));
            Assert.Equal(1, DocumentKinds.SeasonOf(DocumentKinds.Info(kind).ItemId));
        }
    }

    [Fact]
    public void Documents_default_to_season_2_and_keep_season_1_for_the_archive()
    {
        var load = new DocsMapLoad(DocsMapData.Parse(Docs), null) { Season2 = DocsMapData.ParseSeason2(Docs) };
        Assert.Equal("Old spot", Assert.Single(load.Maps![0].Markers).Title);
        Assert.Equal("New spot", Assert.Single(load.Season2[0].Markers).Title);
        Assert.Empty(DocsMapData.ParseSeason2("const MAPS=[];"));
        Assert.Empty(DocsMapData.ParseSeason2("const MAPS=[]; const SEASON_2_MAPS=[broken];"));
        Assert.False(new MapSettings().ShowSeason1Documents);

        var pending = DocumentSpawns.BuildSeason(DocMap(false), load, archivedSeason1: false);
        Assert.Empty(pending.Spots);
        Assert.Contains("Season 2 document spots not published by tarkov.dev yet", pending.Note);

        var current = DocumentSpawns.BuildSeason(DocMap(true), load, archivedSeason1: false);
        var spot = Assert.Single(current.Spots);
        Assert.Equal(50, spot.Position.X);
        Assert.Equal(2, spot.Season);
        Assert.Contains("Season 2", spot.Label);
        Assert.Equal("New spot", Assert.Single(spot.SameTypeOnMap).Title);

        var archived = DocumentSpawns.BuildSeason(DocMap(true), load, archivedSeason1: true);
        var old = Assert.Single(archived.Spots);
        Assert.Equal(1, old.Position.X);
        Assert.Contains("Season 1 (archived pass)", old.Label);
        Assert.Equal("Old spot", Assert.Single(old.SameTypeOnMap).Title);
    }

    private sealed class Source : IFeedSource
    {
        public int Calls;
        public bool Fail;
        public Task<JsonDocument> GetJsonAsync(string path, TimeSpan timeout, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (Fail) throw new HttpRequestException("offline");
            if (path.EndsWith("/maps", StringComparison.Ordinal)) return Task.FromResult(JsonDocument.Parse(MapJson));
            if (path.EndsWith("/tasks", StringComparison.Ordinal))
                return Task.FromResult(JsonDocument.Parse("""{"data":{"tasks":{"q":{"id":"q","name":"Quest","normalizedName":"quest"}}}}"""));
            return Task.FromResult(JsonDocument.Parse("""{"data":{}}"""));
        }
    }

    [Fact]
    public async Task Map_and_quest_caches_refresh_once_after_the_patch()
    {
        var dir = Directory.CreateTempSubdirectory("patch-maps");
        try
        {
            var paths = new MapPaths(dir.FullName);
            var src = new Source();
            int defCalls = 0;
            var defsText = BuildDefinitions();
            MapDataService New() => new(paths, src, (_, _) =>
            {
                defCalls++;
                if (src.Fail) throw new HttpRequestException("offline");
                return Task.FromResult(defsText);
            });

            var first = New();
            await first.GetDefinitionsAsync(default);
            await first.GetMapFeedAsync("regular", default);
            await first.GetTaskFeedAsync("regular", default);
            Assert.Equal(1, defCalls);
            int calls = src.Calls;

            // Simulate caches written by the previous version.
            foreach (var f in Directory.GetFiles(dir.FullName, "*." + PatchCache.Id + ".refreshed", SearchOption.AllDirectories)) File.Delete(f);

            src.Fail = true;
            var offline = New();
            Assert.NotEmpty(await offline.GetDefinitionsAsync(default));
            Assert.NotNull(await offline.GetMapFeedAsync("regular", default));
            Assert.NotNull(await offline.GetTaskFeedAsync("regular", default));
            Assert.True(PatchCache.NeedsRefresh(paths.MapFeedFile("regular")));

            src.Fail = false;
            calls = src.Calls;
            int beforeDefs = defCalls;
            var online = New();
            await online.GetDefinitionsAsync(default);
            await online.GetMapFeedAsync("regular", default);
            await online.GetTaskFeedAsync("regular", default);
            Assert.Equal(beforeDefs + 1, defCalls);
            Assert.Equal(calls + 5, src.Calls);
            Assert.False(PatchCache.NeedsRefresh(paths.MapFeedFile("regular")));

            calls = src.Calls;
            beforeDefs = defCalls;
            var later = New();
            await later.GetDefinitionsAsync(default);
            await later.GetMapFeedAsync("regular", default);
            await later.GetTaskFeedAsync("regular", default);
            Assert.Equal(calls, src.Calls);
            Assert.Equal(beforeDefs, defCalls);
        }
        finally { dir.Delete(true); }
    }

    private static string BuildDefinitions() => JsonSerializer.Serialize(new[]
    {
        new
        {
            normalizedName = "group",
            maps = new[] { "customs", "woods", "factory", "shoreline", "reserve" }.Select(k => new
            {
                key = k, projection = "interactive", bounds = new[] { new[] { 0, 0 }, new[] { 10, 10 } },
            }).ToArray(),
        },
    });

    private sealed class DocsHttp : IWikiHttp
    {
        public int Calls;
        public bool Fail;
        public Task<string> GetStringAsync(Uri url, CancellationToken ct)
        {
            Calls++;
            if (Fail) throw new HttpRequestException("offline");
            return Task.FromResult(Docs);
        }
        public Task<byte[]> GetBytesAsync(Uri url, CancellationToken ct) => throw new HttpRequestException("offline");
    }

    [Fact]
    public async Task Document_cache_refreshes_once_and_reads_both_seasons()
    {
        var dir = Directory.CreateTempSubdirectory("patch-docs");
        try
        {
            var file = Path.Combine(dir.FullName, "map-data.js");
            File.WriteAllText(file, "const MAPS=[{\"id\":\"woods\",\"markers\":[{\"x\":1,\"y\":2,\"category\":\"Financial Doc\"}]}];");
            var http = new DocsHttp { Fail = true };
            var offline = await new DocsMapService(dir.FullName, http).GetMapsAsync();
            Assert.NotNull(offline.Maps);
            Assert.NotNull(offline.Note);

            http.Fail = false;
            http.Calls = 0;
            var fresh = await new DocsMapService(dir.FullName, http).GetMapsAsync();
            Assert.Equal(1, http.Calls);
            Assert.Single(fresh.Season2);

            var cached = await new DocsMapService(dir.FullName, http).GetMapsAsync();
            Assert.Equal(1, http.Calls);
            Assert.Single(cached.Season2);
        }
        finally { dir.Delete(true); }
    }
}
