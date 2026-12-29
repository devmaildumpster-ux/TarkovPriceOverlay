using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Labyrinth;
using TarkovOverlay.Maps.Local;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class LabyrinthPuzzleTests
{
    private static readonly LabyrinthPuzzleCatalog Cat = LabyrinthPuzzleCatalog.Default;

    [Theory]
    [InlineData(1, -37.44, 0.54, 73.80)]
    [InlineData(2, 5.98, 0.57, -33.47)]
    [InlineData(3, -50.28, 0.59, -15.90)]
    [InlineData(4, 23.37, 0.07, 51.88)]
    [InlineData(5, 42.85, -0.13, 31.46)]
    public void Each_start_spawn_detects_its_chamber(int expectedChamber, double x, double y, double z)
    {
        var room = Cat.DetectRoom(new Vec3(x, y, z));
        Assert.NotNull(room);
        Assert.Equal(expectedChamber, room!.Chamber);

        // Slightly offset inside the room still detects the same chamber
        var nearby = Cat.DetectRoom(new Vec3(x + 2.5, y, z - 2.0));
        Assert.NotNull(nearby);
        Assert.Equal(expectedChamber, nearby!.Chamber);
    }

    [Fact]
    public void Far_point_returns_no_room()
    {
        // Central Labyrinth area (>25 m from every start spawn)
        Assert.Null(Cat.DetectRoom(new Vec3(-5.0, 0.0, 15.0)));
        Assert.Null(Cat.DetectRoom(new Vec3(200.0, 0.0, 200.0)));
    }

    [Fact]
    public void Room_lock_persists_across_movement_and_resets_on_new_raid_or_map_change()
    {
        var session = new LabyrinthSession(Cat);

        // Not on Labyrinth: ignored
        Assert.False(session.OnPosition("customs", new Vec3(-37.44, 0.54, 73.80)));
        Assert.Null(session.ActiveChamber);

        // First Labyrinth position locks Chamber 1
        Assert.True(session.OnPosition("the-labyrinth", new Vec3(-37.44, 0.54, 73.80)));
        Assert.Equal(1, session.ActiveChamber);
        Assert.False(session.IsManual);

        // Walking into Chamber 4 or central does not change the locked room
        Assert.False(session.OnPosition("the-labyrinth", new Vec3(23.37, 0.07, 51.88)));
        Assert.Equal(1, session.ActiveChamber);

        // Step checklist persists while locked
        session.SetStepCompleted("c1-key", true);
        Assert.True(session.IsStepCompleted("c1-key"));

        // New raid resets the lock and completed steps
        Assert.True(session.OnRaidKey("raid-1"));
        Assert.Null(session.ActiveChamber);
        Assert.False(session.IsStepCompleted("c1-key"));

        // Same raid key does not reset again
        Assert.True(session.OnPosition("the-labyrinth", new Vec3(42.85, -0.13, 31.46)));
        Assert.Equal(5, session.ActiveChamber);
        Assert.False(session.OnRaidKey("raid-1"));
        Assert.Equal(5, session.ActiveChamber);

        // Manual override works and clears steps
        Assert.True(session.SelectManual(3));
        Assert.Equal(3, session.ActiveChamber);
        Assert.True(session.IsManual);

        // Leaving Labyrinth resets
        Assert.True(session.OnMapChanged("icebreaker"));
        Assert.Null(session.ActiveChamber);
    }

    [Fact]
    public void Marker_assignment_explicitly_assigns_ch5_torches_floor_tags_handwheels_and_keeps_ch4_placeholder()
    {
        var mapInfo = new MapInfo(
            "lab-id", "The Labyrinth", "the-labyrinth", "Labyrinth", null,
            Array.Empty<ExtractInfo>(),
            Array.Empty<TransitInfo>(),
            new[]
            {
                new SwitchInfo("826f3ecfc95273700aec28b1a61eaa470a6ebc90", "switch_Labyrinth_DesignStaff_00005_Interactive_button_13", new Vec3(-31.73, 2.08, 58.21)),
                new SwitchInfo("0f6a9ab8c77afe7609feaec4e2053c9e709a632f", "switch_set_valve_01_Valve_PlaceHolder", new Vec3(2.66, 2.11, -31.71)),
                new SwitchInfo("renamed-id", "switch_Labyrinth_DesignStaff_00006_Gaz_cutter_PlaceHolder", new Vec3(40.18, 0.30, 19.19)),
                new SwitchInfo("a0296ed1d29971b48190ab776b8940c57a56d4cd", "switch_disable_traps_04_INTERACTIVE_Toggle_Trap_Switch", new Vec3(46.42, 1.03, 11.08)),
            })
        {
            LootLoose = new[]
            {
                // Ch1 key
                new LootLooseSpot(new[] { "679baa2c61f588ae2b062a24" }, new Vec3(-42.56, 0.50, 64.85)),
                // Ch2 upstairs handwheels
                new LootLooseSpot(new[] { "678fa929819ddc4c350c0317" }, new Vec3(9.22, 4.07, -32.39)),
                new LootLooseSpot(new[] { "678fa929819ddc4c350c0317" }, new Vec3(4.75, 5.38, -31.40)),
                // Ch3 gas torch
                new LootLooseSpot(new[] { "67ab3d4b83869afd170fdd3f" }, new Vec3(-35.04, 0.61, -18.01)),
                // Ch5 gas torches (geometrically closer to Ch4 spawn, must be explicitly assigned to Ch5!)
                new LootLooseSpot(new[] { "67ab3d4b83869afd170fdd3f" }, new Vec3(37.24, -0.54, 45.23)),
                new LootLooseSpot(new[] { "67ab3d4b83869afd170fdd3f" }, new Vec3(33.86, -0.43, 55.94)),
                new LootLooseSpot(new[] { "67ab3d4b83869afd170fdd3f" }, new Vec3(38.04, -0.49, 48.32)),
                new LootLooseSpot(new[] { "67ab3d4b83869afd170fdd3f" }, new Vec3(31.26, -0.48, 47.80)),
                // Ch4 key
                new LootLooseSpot(new[] { "679baa9091966fe40408f149" }, new Vec3(18.36, 0.61, 61.93)),
            },
            Locks = new[]
            {
                new LockSpot("679baa2c61f588ae2b062a24", new Vec3(-31.01, 1.76, 58.91), null),
                new LockSpot("679baa9091966fe40408f149", new Vec3(17.14, 1.15, 62.86), null),
            },
        };

        var markers = Cat.ResolveMarkers(mapInfo);

        // Ch5 torches must be in Chamber 5, zero torches in Chamber 4
        var ch5Torches = markers.Where(m => m.Chamber == 5 && m.Kind == LabyrinthMarkerKind.ToolSpawn).ToList();
        Assert.Equal(4, ch5Torches.Count);
        Assert.DoesNotContain(markers, m => m.Chamber == 4 && m.Kind == LabyrinthMarkerKind.ToolSpawn);

        // Ch3 has its own torch
        Assert.Single(markers, m => m.Chamber == 3 && m.Kind == LabyrinthMarkerKind.ToolSpawn);

        // Ch2 handwheels are floor-tagged Upstairs
        var ch2Wheels = markers.Where(m => m.Chamber == 2 && m.Kind == LabyrinthMarkerKind.ToolSpawn).ToList();
        Assert.Equal(2, ch2Wheels.Count);
        Assert.All(ch2Wheels, w => Assert.Equal("Upstairs", w.FloorTag));

        // Ch5 burn door matched even when its switch ID changed (via nameContains fallback)
        Assert.Single(markers, m => m.Chamber == 5 && m.Kind == LabyrinthMarkerKind.BurnDoor);

        // Ch4 crawl hole is a placeholder with null position: step exists, no crawl-hole marker emitted
        var ch4 = Cat.ByChamber(4)!;
        Assert.Contains(ch4.Steps, s => s.HasPlaceholderMarker && s.Id == "c4-crawl" && s.Number == 3);
        Assert.Contains(Cat.Placeholders, p => p.Chamber == 4 && p.IsPlaceholder && p.Position == null);
        Assert.DoesNotContain(markers, m => m.Id == "c4-crawl-hole");
    }

    [Fact]
    public void Labyrinth_positions_project_cleanly_through_rotation_270()
    {
        // Standard tarkov.dev Labyrinth definition (rotation 270)
        var defs = MapDataService.LoadFallbackDefinitions();
        var standard = MapDefinitionParser.Resolve(defs, "the-labyrinth");
        Assert.NotNull(standard);
        Assert.Equal(270, standard!.CoordinateRotation);

        var rect = standard.BoundsRect;
        foreach (var room in Cat.Rooms)
        {
            var pt = standard.Projection.ToMap(room.Spawn);
            Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y));
            Assert.True(pt.X >= rect.X - 5 && pt.X <= rect.X + rect.Width + 5, $"Ch{room.Chamber} X={pt.X} outside {rect}");
            Assert.True(pt.Y >= rect.Y - 5 && pt.Y <= rect.Y + rect.Height + 5, $"Ch{room.Chamber} Y={pt.Y} outside {rect}");
        }

        // Local generated Labyrinth map registration (display rotation 270)
        var localReg = new LocalMapRegistration("the-labyrinth", 2048, 2048, -60, 60, -45, 85);
        int rotCw = LocalMapRegistration.DisplayRotationCw("the-labyrinth", standard);
        Assert.Equal(270, rotCw);
        var (tr, coordRot) = localReg.TransformForRotation(rotCw);
        var localProj = new MapTransform(tr, coordRot);
        var placement = localReg.DisplayPlacement(rotCw);
        var c1 = localProj.ToMap(Cat.ByChamber(1)!.Spawn);
        var c2 = localProj.ToMap(Cat.ByChamber(2)!.Spawn);
        Assert.True(double.IsFinite(c1.X) && double.IsFinite(c1.Y));
        Assert.True(double.IsFinite(c2.X) && double.IsFinite(c2.Y));
        Assert.NotEqual(c1, c2);
        Assert.InRange(c1.X, placement.X, placement.Right);
        Assert.InRange(c1.Y, placement.Y, placement.Bottom);
        Assert.InRange(c2.X, placement.X, placement.Right);
        Assert.InRange(c2.Y, placement.Y, placement.Bottom);
    }
}
