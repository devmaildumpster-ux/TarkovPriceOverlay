using System.Text.Json.Nodes;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Labyrinth;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class LabyrinthStepOrderTests
{
    private static readonly LabyrinthPuzzleCatalog Cat = LabyrinthPuzzleCatalog.Default;
    private static readonly Vec3 Valve = new(2.66, 2.11, -31.71);
    private const string ValveId = "0f6a9ab8c77afe7609feaec4e2053c9e709a632f";

    private static MapInfo Map(params SwitchInfo[] switches) =>
        new("lab-id", "The Labyrinth", "the-labyrinth", "Labyrinth", null,
            Array.Empty<ExtractInfo>(), Array.Empty<TransitInfo>(), switches);

    private static MapInfo FullMap() => Map(
        new SwitchInfo("826f3ecfc95273700aec28b1a61eaa470a6ebc90", "Toxic Pool Trap Switch", new Vec3(-31.73, 2.08, 58.21)),
        new SwitchInfo(ValveId, "Steam Trap Switch", Valve),
        new SwitchInfo("8f955feb9400b5a67957b76d5c853b5431517b0d", "Fire Trap Switch", new Vec3(-43.59, 1.57, -10.92)),
        new SwitchInfo("a8cb8a737ec186cd836b43128170e854b8bab750", "Sealed Door", new Vec3(-49.35, 1.70, -11.76)),
        new SwitchInfo("bcfc84e5f79404bd840676050525ec5e44cfbb76", "Shotgun Trap Switch", new Vec3(25.40, 1.37, 59.45)),
        new SwitchInfo("6bfdec06869b8a511144243c319bbe63d18cb888", "Sealed Door", new Vec3(40.18, 0.30, 19.19)),
        new SwitchInfo("a0296ed1d29971b48190ab776b8940c57a56d4cd", "Toxic Puddle Trap Switch", new Vec3(46.42, 1.03, 11.08))) with
    {
        Locks = new[]
        {
            new LockSpot("679baa2c61f588ae2b062a24", new Vec3(-31.01, 1.76, 58.91), null),
            new LockSpot("679baa4f59b8961f370dd683", new Vec3(-2.48, 2.29, -34.20), null),
            new LockSpot("679baa5a59b8961f370dd685", new Vec3(-30.08, 2.02, -15.52), null),
            new LockSpot("679baa9091966fe40408f149", new Vec3(17.14, 1.15, 62.86), null),
        },
        LootLoose = new[]
        {
            new LootLooseSpot(new[] { "679baa2c61f588ae2b062a24" }, new Vec3(-42.57, 0.50, 64.85)),
            new LootLooseSpot(new[] { "679baa4f59b8961f370dd683" }, new Vec3(7.25, 0.73, -31.91)),
            new LootLooseSpot(new[] { "678fa929819ddc4c350c0317" }, new Vec3(9.22, 4.07, -32.39)),
            new LootLooseSpot(new[] { "679baa5a59b8961f370dd685" }, new Vec3(-50.45, 0.76, -13.38)),
            new LootLooseSpot(new[] { "67ab3d4b83869afd170fdd3f" }, new Vec3(-29.26, 0.45, -20.05)),
            new LootLooseSpot(new[] { "679baa9091966fe40408f149" }, new Vec3(18.36, 0.61, 61.93)),
            new LootLooseSpot(new[] { "67ab3d4b83869afd170fdd3f" }, new Vec3(37.24, -0.54, 45.23)),
        },
    };

    public static IEnumerable<object[]> ExpectedRooms()
    {
        yield return new object[] { 1, new[] { "c1-key", "c1-door", "c1-btn" }, new[] { "side rooms", "left side room", "wait for the gas" } };
        yield return new object[] { 2, new[] { "c2-key", "c2-door", "c2-wheel", "c2-valve", "c2-exit" }, new[] { "near your spawn", "red door", "upstairs", "shut off the steam", "kills instantly" } };
        yield return new object[] { 3, new[] { "c3-key", "c3-door", "c3-torch", "c3-burn", "c3-btn", "c3-exit" }, new[] { "Key 03", "far door", "gas torch", "near the start", "Button 12", "tripwires" } };
        yield return new object[] { 4, new[] { "c4-key", "c4-door", "c4-crawl", "c4-switch", "c4-exit" }, new[] { "Key 04", "Unlock the door", "crawl", "blue cabinet", "Leave" } };
        yield return new object[] { 5, new[] { "c5-torch", "c5-burn", "c5-lever", "c5-exit" }, new[] { "right-hand room", "round door in the left side room", "drawbridge", "toxic puddle" } };
    }

    [Theory]
    [MemberData(nameof(ExpectedRooms))]
    public void Each_room_has_the_correct_step_order_and_marker_badges(int chamber, string[] expectedIds, string[] expectedText)
    {
        var room = Cat.ByChamber(chamber)!;
        Assert.Equal(expectedIds, room.Steps.Select(s => s.Id));
        Assert.Equal(Enumerable.Range(1, expectedIds.Length), room.Steps.Select(s => s.Number));

        var markers = Cat.MarkersForRoom(Cat.ResolveMarkers(FullMap()), chamber);
        foreach (var step in room.Steps)
        {
            Assert.Contains(expectedText[step.Number - 1], step.Text, StringComparison.OrdinalIgnoreCase);
            foreach (var tag in step.MarkerTags)
            {
                if (tag == "crawl")
                {
                    Assert.DoesNotContain(markers, m => m.StepNumber == step.Number);
                    Assert.Contains(Cat.Placeholders, p => p.Chamber == chamber && p.StepNumber == step.Number && p.Position == null);
                    continue;
                }
                var kind = tag switch
                {
                    "key" => LabyrinthMarkerKind.KeySpawn,
                    "tool" => LabyrinthMarkerKind.ToolSpawn,
                    "lock" => LabyrinthMarkerKind.LockedDoor,
                    "burn" => LabyrinthMarkerKind.BurnDoor,
                    "switch" => LabyrinthMarkerKind.Switch,
                    "hazard" => LabyrinthMarkerKind.Hazard,
                    _ => throw new InvalidOperationException(tag),
                };
                var linked = markers.Where(m => m.Kind == kind).ToList();
                Assert.NotEmpty(linked);
                Assert.All(linked, m => Assert.Equal(step.Number, m.StepNumber));
            }
        }
        Assert.All(markers, m =>
        {
            Assert.DoesNotContain("placeholder", m.Label, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("placeholder", m.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(m.Label, @"\b[xyz]\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        });
        if (chamber == 5)
            Assert.DoesNotContain(markers, m => m.Kind is LabyrinthMarkerKind.KeySpawn or LabyrinthMarkerKind.LockedDoor);
    }

    [Fact]
    public void Chamber_2_red_door_is_separate_from_the_exit_and_controls_match_research()
    {
        var all = Cat.ResolveMarkers(FullMap());
        var door = Assert.Single(all, m => m.Chamber == 2 && m.Kind == LabyrinthMarkerKind.LockedDoor);
        Assert.Equal("Red door", door.Label);
        Assert.Equal(2, door.StepNumber);
        Assert.Equal(new Vec3(-2.48, 2.29, -34.20), door.Position);
        Assert.DoesNotContain("exit door", door.Label, StringComparison.OrdinalIgnoreCase);

        void Check(int chamber, LabyrinthMarkerKind kind, int step, Vec3 position)
        {
            var m = Assert.Single(all, x => x.Chamber == chamber && x.Kind == kind);
            Assert.Equal(step, m.StepNumber);
            Assert.Equal(position, m.Position);
        }
        Check(2, LabyrinthMarkerKind.Switch, 4, Valve);
        Check(3, LabyrinthMarkerKind.BurnDoor, 4, new Vec3(-49.35, 1.70, -11.76));
        Check(3, LabyrinthMarkerKind.Switch, 5, new Vec3(-43.59, 1.57, -10.92));
        Check(4, LabyrinthMarkerKind.Switch, 4, new Vec3(25.40, 1.37, 59.45));
        Check(5, LabyrinthMarkerKind.BurnDoor, 2, new Vec3(40.18, 0.30, 19.19));
        Check(5, LabyrinthMarkerKind.Switch, 3, new Vec3(46.42, 1.03, 11.08));

        var wheel = Assert.Single(all, m => m.Chamber == 2 && m.Kind == LabyrinthMarkerKind.ToolSpawn);
        Assert.Equal("Handwheel ↑", wheel.Label);
    }

    [Theory]
    [InlineData(ValveId, "renamed switch", 2.70)]
    [InlineData("changed-id", "switch_set_valve_01_Valve_PlaceHolder", 2.70)]
    [InlineData("changed-id", "Steam Trap Switch", 2.70)]
    [InlineData("changed-id", "unknown renamed switch", 2.70)]
    public void Chamber_2_valve_pipe_binds_by_id_name_or_nearby_position(string id, string name, double x)
    {
        var live = new Vec3(x, 2.11, -31.71);
        var map = Map(
            new SwitchInfo("far-away", "unknown", new Vec3(20, 2, 20)),
            new SwitchInfo(id, name, live));
        var valve = Assert.Single(Cat.ResolveMarkers(map), m => m.Chamber == 2 && m.Kind == LabyrinthMarkerKind.Switch);
        Assert.Equal(live, valve.Position);
        Assert.Equal("Valve", valve.Label);
        Assert.Equal(4, valve.StepNumber);
    }

    [Fact]
    public void Chamber_2_valve_pipe_uses_saved_position_when_feed_has_no_usable_match()
    {
        foreach (var map in new MapInfo?[]
        {
            null,
            Map(),
            Map(new SwitchInfo("other", "unknown", new Vec3(8, 2.11, -31.71))),
            Map(new SwitchInfo(ValveId, "Steam Trap Switch", null)),
            Map(new SwitchInfo(ValveId, "Steam Trap Switch", new Vec3(double.NaN, 0, 0))),
        })
        {
            var valve = Assert.Single(Cat.ResolveMarkers(map), m => m.Chamber == 2 && m.Kind == LabyrinthMarkerKind.Switch);
            Assert.InRange(valve.Position.X, 2.65, 2.67);
            Assert.InRange(valve.Position.Y, 2.10, 2.12);
            Assert.InRange(valve.Position.Z, -31.72, -31.70);
            Assert.Equal("Valve", valve.Label);
            Assert.Equal(4, valve.StepNumber);
        }
    }

    [Fact]
    public void Chamber_2_valve_prefers_id_then_nearest_position()
    {
        var byId = new Vec3(2.80, 2.11, -31.71);
        var nearest = new Vec3(2.67, 2.11, -31.71);
        var nearer = new Vec3(3.5, 2.11, -31.71);
        var idResult = Assert.Single(Cat.ResolveMarkers(Map(
            new SwitchInfo("a", "Steam Trap Switch", nearest),
            new SwitchInfo(ValveId, "Steam Trap Switch", byId))), m => m.Chamber == 2 && m.Kind == LabyrinthMarkerKind.Switch);
        Assert.Equal(byId, idResult.Position);

        var posResult = Assert.Single(Cat.ResolveMarkers(Map(
            new SwitchInfo("a", "unknown", nearer),
            new SwitchInfo("b", "unknown", nearest))), m => m.Chamber == 2 && m.Kind == LabyrinthMarkerKind.Switch);
        Assert.Equal(nearest, posResult.Position);
    }

    [Fact]
    public void Bound_markers_never_expose_placeholder_text()
    {
        using var stream = typeof(LabyrinthPuzzleCatalog).Assembly.GetManifestResourceStream("TarkovOverlay.Maps.labyrinth-puzzles.json")!;
        var root = JsonNode.Parse(stream)!;
        var rooms = root["rooms"]!.AsArray();
        var valve = rooms[1]!["rules"]!["switches"]![0]!;
        valve["label"] = "VALVEPIPE PlaceHolder";
        valve["detail"] = "Placeholder";
        var crawl = rooms[3]!["rules"]!["placeholders"]![0]!;
        crawl["position"] = new JsonObject { ["x"] = 20.0, ["y"] = 0.1, ["z"] = 61.0 };

        var markers = LabyrinthPuzzleCatalog.Load(root.ToJsonString()).ResolveMarkers(FullMap());
        Assert.All(markers, m =>
        {
            Assert.DoesNotContain("placeholder", m.Label, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("placeholder", m.Detail, StringComparison.OrdinalIgnoreCase);
        });
        var boundCrawl = Assert.Single(markers, m => m.Id == "c4-crawl-hole");
        Assert.Equal("Crawl hole", boundCrawl.Label);
        Assert.Equal(3, boundCrawl.StepNumber);
    }
}
