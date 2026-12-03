using TarkovOverlay.Maps.Position;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>1.7.1: choosing a map in the dropdown must stick (the view used to snap back to the last raid / screenshot map).</summary>
public class MapFollowPolicyTests
{
    private static string Fix(long ticks, string file = "shot.png") => MapFollowPolicy.FixKey(file, ticks, 10, 2, -5);

    [Fact]
    public void Without_a_manual_pick_everything_follows()
    {
        var p = new MapFollowPolicy();
        Assert.True(p.ShouldFollowFix(Fix(1)));
        Assert.True(p.ShouldFollowRaid(MapFollowPolicy.RaidKey("InRaid", "factory")));
    }

    [Fact]
    public void Old_screenshot_does_not_pull_a_manually_picked_map_back()
    {
        var p = new MapFollowPolicy();
        p.UserPicked(Fix(100), MapFollowPolicy.RaidKey("Menu", "factory"));
        // redrawing the picked map re-evaluates the same stale fix: must not switch (the v1.7.0 snap-back)
        Assert.False(p.ShouldFollowFix(Fix(100)));
        Assert.False(p.ShouldFollowFix(Fix(100)));
    }

    [Fact]
    public void A_new_screenshot_follows_again()
    {
        var p = new MapFollowPolicy();
        p.UserPicked(Fix(100), MapFollowPolicy.RaidKey("InRaid", "factory"));
        Assert.True(p.ShouldFollowFix(Fix(200)));
        Assert.True(p.ShouldFollowFix(MapFollowPolicy.FixKey("other.png", 100, 10, 2, -5)));
    }

    [Fact]
    public void Same_raid_state_does_not_snap_back_but_a_new_raid_does()
    {
        var p = new MapFollowPolicy();
        p.UserPicked(null, MapFollowPolicy.RaidKey("InRaid", "factory"));
        Assert.False(p.ShouldFollowRaid(MapFollowPolicy.RaidKey("InRaid", "factory"))); // log noise while still in that raid
        Assert.True(p.ShouldFollowRaid(MapFollowPolicy.RaidKey("Loading", "customs")));  // a new raid loading
        Assert.True(p.ShouldFollowRaid(MapFollowPolicy.RaidKey("Loading", "factory")));  // same map, new raid
    }

    [Fact]
    public void Picking_again_re_pins_to_the_current_state()
    {
        var p = new MapFollowPolicy();
        p.UserPicked(Fix(1), MapFollowPolicy.RaidKey("Menu", null));
        Assert.True(p.ShouldFollowFix(Fix(2)));
        p.UserPicked(Fix(2), MapFollowPolicy.RaidKey("Menu", null));
        Assert.False(p.ShouldFollowFix(Fix(2)));
        Assert.True(p.IsPinned);
    }

    [Fact]
    public void Pick_with_no_screenshot_still_follows_the_first_one()
    {
        var p = new MapFollowPolicy();
        p.UserPicked(null, MapFollowPolicy.RaidKey("Menu", null));
        Assert.True(p.ShouldFollowFix(Fix(5)));
    }
}
