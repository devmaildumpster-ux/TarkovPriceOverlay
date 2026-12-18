using TarkovOverlay.Core.Settings;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>1.8.1: saved window positions. -32000,-32000 (closed while minimized) must never be restored.</summary>
public class WindowPlacementTests
{
    // Two 1920×1080 monitors side by side, the second one on the left (negative coordinates).
    private static readonly PlacementRect[] TwoMonitorsLeft =
    {
        new(0, 0, 1920, 1040),
        new(-1920, 0, 1920, 1040),
    };
    private static readonly PlacementRect[] OneMonitor = { new(0, 0, 1920, 1040) };
    private static readonly PlacementRect Empty = new(0, 0, 0, 0);

    [Theory]
    [InlineData(-32000, -32000)]
    [InlineData(-32000, 100)]
    [InlineData(100, -32000)]
    [InlineData(-16000, -16000)] // minimized placeholder scaled by DPI
    public void Minimized_placeholder_is_never_restored(double l, double t)
    {
        Assert.False(WindowPlacement.CanRestore(l, t, 1040, 760, TwoMonitorsLeft));
        Assert.False(WindowPlacement.IsRealCoordinate(l) && WindowPlacement.IsRealCoordinate(t));
    }

    [Theory]
    [InlineData(-1900, 20)]    // on the left monitor
    [InlineData(-1920, 0)]     // its top-left corner
    [InlineData(-1000, 500)]
    [InlineData(100, 100)]     // primary
    [InlineData(1700, 900)]    // partly off the right/bottom edge, title bar still reachable
    [InlineData(-60, 10)]      // straddling the boundary between the two monitors
    public void Real_positions_including_a_left_hand_monitor_are_restored(double l, double t) =>
        Assert.True(WindowPlacement.CanRestore(l, t, 1040, 760, TwoMonitorsLeft));

    [Fact]
    public void Monitor_above_primary_negative_top_is_valid() =>
        Assert.True(WindowPlacement.CanRestore(200, -1000, 1040, 760, new[] { new PlacementRect(0, 0, 1920, 1040), new PlacementRect(0, -1080, 1920, 1040) }));

    [Theory]
    [InlineData(5000, 100)]     // far right, monitor unplugged
    [InlineData(100, 3000)]     // below everything
    [InlineData(-5000, 100)]    // far left of the left monitor
    [InlineData(100, -900)]     // above, title bar gone
    [InlineData(1900, 100)]     // only 20 px of the window on screen
    [InlineData(100, 1035)]     // title bar below the work area / taskbar
    public void Completely_or_nearly_off_screen_positions_are_rejected(double l, double t) =>
        Assert.False(WindowPlacement.CanRestore(l, t, 1040, 760, OneMonitor));

    [Fact]
    public void Position_in_a_gap_between_monitors_is_rejected()
    {
        // left monitor is shorter and top-aligned? Use one placed lower so there's empty space beside the primary.
        var mons = new[] { new PlacementRect(0, 0, 1920, 1040), new PlacementRect(-1920, 600, 1920, 480) };
        Assert.False(WindowPlacement.CanRestore(-1500, 50, 600, 400, mons));
        Assert.True(WindowPlacement.CanRestore(-1500, 650, 600, 400, mons));
    }

    [Fact]
    public void Missing_or_non_finite_values_are_rejected()
    {
        Assert.False(WindowPlacement.CanRestore(null, 10, 1040, 760, OneMonitor));
        Assert.False(WindowPlacement.CanRestore(10, null, 1040, 760, OneMonitor));
        Assert.False(WindowPlacement.CanRestore(double.NaN, 10, 1040, 760, OneMonitor));
        Assert.False(WindowPlacement.CanRestore(10, double.PositiveInfinity, 1040, 760, OneMonitor));
        Assert.False(WindowPlacement.CanRestore(10, 10, 1040, 760, Array.Empty<PlacementRect>()));
    }

    [Fact]
    public void Normal_window_saves_its_position() =>
        Assert.Equal((120.0, 80.0), WindowPlacement.PositionToSave(true, 120, 80, Empty));

    [Fact]
    public void Minimized_window_saves_restore_bounds_not_minus_32000() =>
        Assert.Equal((300.0, 200.0), WindowPlacement.PositionToSave(false, -32000, -32000, new PlacementRect(300, 200, 1040, 760)));

    [Fact]
    public void Minimized_window_without_restore_bounds_keeps_previous_save()
    {
        Assert.Null(WindowPlacement.PositionToSave(false, -32000, -32000, Empty));
        Assert.Null(WindowPlacement.PositionToSave(false, -32000, -32000, new PlacementRect(-32000, -32000, 160, 28)));
    }

    [Fact]
    public void Minimized_placeholder_is_never_saved_even_if_reported_as_normal() =>
        Assert.Null(WindowPlacement.PositionToSave(true, -32000, -32000, Empty));

    [Fact]
    public void Left_monitor_position_is_saved() =>
        Assert.Equal((-1800.0, 40.0), WindowPlacement.PositionToSave(true, -1800, 40, Empty));
}
