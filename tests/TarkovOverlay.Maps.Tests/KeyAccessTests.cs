using TarkovOverlay.Maps.Loot;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class KeyAccessTests
{
    [Fact]
    public void Lists_each_map_a_key_opens_with_lock_type()
    {
        var feed = BossAreaTests.Feed();
        Assert.Equal(new[] { "Sample Port (door)", "Terminal (door)" }, KeyAccess.Doors(feed, "item-room-key"));
    }

    [Fact]
    public void Notes_locks_that_need_power()
    {
        Assert.Equal(new[] { "Sample Port (door, needs power)" }, KeyAccess.Doors(BossAreaTests.Feed(), "item-power-key"));
    }

    [Fact]
    public void Unknown_key_opens_nothing() => Assert.Empty(KeyAccess.Doors(BossAreaTests.Feed(), "nope"));

    [Fact]
    public void Several_locks_on_one_map_are_counted()
    {
        var feed = BossAreaTests.Feed();
        var m = feed.Maps[0];
        feed.Maps[0] = m with { Locks = m.Locks.Append(m.Locks[0] with { Position = new(1, 1, 1) }).ToList() };
        Assert.Equal("Sample Port ×2 (door)", KeyAccess.Doors(feed, "item-room-key")[0]);
    }
}
