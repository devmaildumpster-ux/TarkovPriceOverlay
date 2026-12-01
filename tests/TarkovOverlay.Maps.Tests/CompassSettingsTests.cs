using TarkovOverlay.Maps.Settings;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class CompassSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tpo-compass-" + Guid.NewGuid().ToString("N"));

    public CompassSettingsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Defaults_enable_the_compass_and_live_tracking()
    {
        var file = Path.Combine(_dir, "missing.json");
        var s = new MapSettingsStore(file).Settings;
        Assert.True(s.ShowFpsCompass);
        Assert.True(s.CompassLiveTracking);
        Assert.Equal(63, s.CompassFov);
        Assert.Equal(8, s.CompassFadeSeconds);
        Assert.Null(s.PrimaryCompassTaskId);
        Assert.Null(s.PrimaryCompassObjectiveId);
    }

    [Fact]
    public void Fov_and_fade_are_clamped_on_load()
    {
        var file = Path.Combine(_dir, "clamp.json");
        File.WriteAllText(file, """{ "Schema": 2, "CompassFov": 90, "CompassFadeSeconds": 1, "ShowFpsCompass": false }""");
        var s = new MapSettingsStore(file).Settings;
        Assert.False(s.ShowFpsCompass);
        Assert.True(s.CompassLiveTracking); // missing field → default on
        Assert.Equal(75, s.CompassFov);
        Assert.Equal(3, s.CompassFadeSeconds);
    }

    [Fact]
    public void Zero_or_negative_values_become_defaults_then_clamp()
    {
        var file = Path.Combine(_dir, "zero.json");
        File.WriteAllText(file, """{ "CompassFov": 0, "CompassFadeSeconds": -4 }""");
        var s = new MapSettingsStore(file).Settings;
        Assert.Equal(63, s.CompassFov);
        Assert.Equal(8, s.CompassFadeSeconds);
    }

    [Fact]
    public void Round_trip_keeps_toggles_fov_fade_and_primary_pin()
    {
        var file = Path.Combine(_dir, "round.json");
        var store = new MapSettingsStore(file);
        store.Settings.ShowFpsCompass = false;
        store.Settings.CompassLiveTracking = false;
        store.Settings.CompassFov = 50;
        store.Settings.CompassFadeSeconds = 12;
        store.Settings.PrimaryCompassTaskId = "task-1";
        store.Settings.PrimaryCompassObjectiveId = "obj-2";
        store.Save();

        var back = new MapSettingsStore(file).Settings;
        Assert.False(back.ShowFpsCompass);
        Assert.False(back.CompassLiveTracking);
        Assert.Equal(50, back.CompassFov);
        Assert.Equal(12, back.CompassFadeSeconds);
        Assert.Equal("task-1", back.PrimaryCompassTaskId);
        Assert.Equal("obj-2", back.PrimaryCompassObjectiveId);
    }

    [Fact]
    public void Older_settings_files_without_compass_keys_get_the_defaults()
    {
        var file = Path.Combine(_dir, "old.json");
        File.WriteAllText(file, """{ "Schema": 2, "Side": "pmc", "ShowExtracts": true }""");
        var s = new MapSettingsStore(file).Settings;
        Assert.True(s.ShowFpsCompass);
        Assert.True(s.CompassLiveTracking);
        Assert.Equal(63, s.CompassFov);
        Assert.Equal(8, s.CompassFadeSeconds);
        Assert.Equal("pmc", s.Side);
    }
}
