using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Extracts;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Quests;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class CompassSelectionTests
{
    private static readonly Vec3 Player = new(0, 0, 0);

    private static ExtractMarker Ex(string id, string name, ExtractKind kind, double x, double z) =>
        new(id, name, kind, new Vec3(x, 0, z), Array.Empty<Vec3>(), Array.Empty<string>(), false);

    [Fact]
    public void Nearest_extract_is_the_closest_non_transit()
    {
        var list = new[]
        {
            Ex("far", "ZB-014", ExtractKind.Pmc, 400, 0),
            Ex("near", "Outskirts", ExtractKind.Pmc, 80, 60),
            Ex("transit:1", "To Customs", ExtractKind.Transit, 5, 0), // closer, but a transit
        };
        var hit = CompassSelection.NearestExtract(list, Player, listedIds: null);
        Assert.NotNull(hit);
        Assert.Equal(CompassTargetKind.Extract, hit.Kind);
        Assert.Equal("Outskirts", hit.Label);
        Assert.Equal(100, hit.DistanceMeters, 6);
        Assert.Equal(CompassMath.WorldYaw(0, 0, 80, 60), hit.WorldYaw, 6);
    }

    [Fact]
    public void Double_O_list_restricts_the_choice_and_ignores_unlist()
    {
        var list = new[]
        {
            Ex("outskirts", "Outskirts", ExtractKind.Pmc, 10, 0),
            Ex("zb", "ZB-014", ExtractKind.Pmc, 200, 0),
            Ex("bridge", "Bridge V-Ex", ExtractKind.Pmc, 50, 0),
        };
        var listed = new HashSet<string> { "zb", "bridge" };
        var hit = CompassSelection.NearestExtract(list, Player, listed);
        Assert.Equal("Bridge V-Ex", hit!.Label);

        // Closest overall (Outskirts) is not on the list — must not be chosen.
        Assert.NotEqual("Outskirts", hit.Label);
    }

    [Fact]
    public void Empty_double_O_list_returns_nothing_instead_of_falling_back_to_every_exit()
    {
        var list = new[] { Ex("outskirts", "Outskirts", ExtractKind.Pmc, 10, 0) };
        Assert.Null(CompassSelection.NearestExtract(list, Player, new HashSet<string>()));
    }

    [Fact]
    public void Pmc_and_Scav_lists_are_already_side_filtered_the_selector_just_sorts()
    {
        // ExtractFilter is what applies PMC/Scav; the selector is given the already-filtered set.
        var pmc = new[]
        {
            Ex("gate3", "Gate 3", ExtractKind.Pmc, 300, 0),
            Ex("office", "Office Window", ExtractKind.Scav, 5, 0),
        };
        Assert.Equal("Office Window", CompassSelection.NearestExtract(pmc, Player, null)!.Label);
        var onlyPmc = pmc.Where(e => e.Kind != ExtractKind.Scav).ToList();
        Assert.Equal("Gate 3", CompassSelection.NearestExtract(onlyPmc, Player, null)!.Label);
    }

    [Fact]
    public void Transits_are_used_only_when_no_regular_extract_remains()
    {
        var onlyTransit = new[] { Ex("transit:1", "To Customs", ExtractKind.Transit, 40, 0) };
        Assert.Equal("To Customs", CompassSelection.NearestExtract(onlyTransit, Player, null)!.Label);

        var mixed = new[]
        {
            Ex("transit:1", "To Customs", ExtractKind.Transit, 5, 0),
            Ex("gate", "Gate 3", ExtractKind.Shared, 80, 0),
        };
        Assert.Equal("Gate 3", CompassSelection.NearestExtract(mixed, Player, null)!.Label);

        // Listed transits only.
        var listed = new HashSet<string> { "transit:1" };
        Assert.Equal("To Customs", CompassSelection.NearestExtract(mixed, Player, listed)!.Label);
    }

    private static CompassQuestSpot Q(string task, string obj, string name, string objective, double x, double z, QuestAvailability a, bool pinned) =>
        new(task, obj, name, objective, new Vec3(x, 0, z), a, pinned);

    [Fact]
    public void Manual_primary_wins_even_when_another_objective_is_closer()
    {
        var spots = new[]
        {
            Q("a", "a1", "Shortage", "Find the item", 10, 0, QuestAvailability.Active, true),
            Q("b", "b1", "Delivery", "Hand over", 400, 0, QuestAvailability.Active, true),
        };
        var hit = CompassSelection.QuestObjective(spots, Player, "b", "b1");
        Assert.NotNull(hit);
        Assert.Equal(CompassTargetKind.Quest, hit.Kind);
        Assert.Equal("Delivery", hit.Label);
        Assert.Equal(400, hit.DistanceMeters, 6);
    }

    [Fact]
    public void Missing_or_off_map_primary_falls_back_to_nearest_active_pinned()
    {
        var spots = new[]
        {
            Q("near", "n1", "Debut", "Kill 5 scavs", 20, 0, QuestAvailability.Active, true),
            Q("far", "f1", "Checking", "Find item", 300, 0, QuestAvailability.Active, true),
            Q("avail", "v1", "Available one", "Visit", 5, 0, QuestAvailability.Available, false),
        };
        // Primary is for a quest not on this map.
        var hit = CompassSelection.QuestObjective(spots, Player, "missing", "x");
        Assert.Equal("Debut", hit!.Label);

        // No primary at all: same fallback (nearest active+pinned).
        Assert.Equal("Debut", CompassSelection.QuestObjective(spots, Player, null, null)!.Label);
    }

    [Fact]
    public void Fallback_prefers_active_pinned_then_any_active_then_any_pinned()
    {
        var onlyActiveUnpinned = new[]
        {
            Q("a", "1", "Active far", "Go", 200, 0, QuestAvailability.Active, false),
            Q("b", "1", "Active near", "Go", 30, 0, QuestAvailability.Active, false),
            Q("c", "1", "Pinned available", "Go", 5, 0, QuestAvailability.Available, true),
        };
        Assert.Equal("Active near", CompassSelection.QuestObjective(onlyActiveUnpinned, Player, null, null)!.Label);

        var onlyPinned = new[]
        {
            Q("c", "1", "Pinned available", "Go", 5, 0, QuestAvailability.Available, true),
            Q("d", "1", "Locked", "Go", 1, 0, QuestAvailability.Locked, false),
        };
        Assert.Equal("Pinned available", CompassSelection.QuestObjective(onlyPinned, Player, null, null)!.Label);

        Assert.Null(CompassSelection.QuestObjective(Array.Empty<CompassQuestSpot>(), Player, null, null));
    }

    [Fact]
    public void Primary_with_several_spots_picks_the_nearest_of_that_objective()
    {
        var spots = new[]
        {
            Q("t", "o1", "The Punisher", "Find the stash", 80, 0, QuestAvailability.Active, true),
            Q("t", "o1", "The Punisher", "Find the stash", 20, 0, QuestAvailability.Active, true),
            Q("t", "o2", "The Punisher", "Kill scavs", 5, 0, QuestAvailability.Active, true),
        };
        var hit = CompassSelection.QuestObjective(spots, Player, "t", "o1");
        Assert.Equal(20, hit!.DistanceMeters, 6);
        Assert.Equal("t:o1", hit.Id);
    }
}
