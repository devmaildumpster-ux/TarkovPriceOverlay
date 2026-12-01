using TarkovOverlay.Maps.Extracts;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>
/// 1.4.1 report (Factory, PvE, Scav): the in-game list was
///   EXIT01 Gate 3 · EXIT02 Camera Bunker Door · EXIT03 Office Window
///   plus red transits, under a green "Find an extraction point" header,
/// but the map crossed out Gate 3 (a short name) after a successful read of the other two.
/// Scav raids label rows EXIT01..EXIT99, not EXFIL01..EXFIL99.
/// </summary>
public class ExitListFactoryTests
{
    private static readonly string[] Listed = { "Gate 3", "Camera Bunker Door", "Office Window" };
    private static readonly string[] NotListed = { "Gate 0", "Gate 2", "Cellars", "Med Tent Gate", "Smugglers' Passage", "Courtyard Gate" };

    private static readonly string[] ScreenshotLines =
    {
        "Find an extraction point    0:19:49",
        "EXIT01  Gate 3",
        "EXIT02  Camera Bunker Door",
        "EXIT03  Office Window",
        "TRANSIT01  Transit to Woods    0:00:49",
        "TRANSIT02  Transit to Customs    0:00:49",
        "TRANSIT03  Transit to The Lab    0:00:49",
        "TerraGroup Labs access keycard required (1)",
    };

    /// <summary>The reader matches only non-transit extracts, with every extract drawn when the side is unknown.</summary>
    private static (List<ExtractMarker> Markers, HashSet<string> ListedIds) Run(IEnumerable<string> lines)
    {
        var factory = Fx.Maps.ByNormalizedName("factory")!;
        var markers = ExtractFilter.For(factory, side: null, includeTransits: false);
        var ids = ExitListMatcher.MatchLines(lines, markers.Select(m => (m.Id, m.Name))).Select(m => m.ExtractId).ToHashSet();
        return (markers, ids);
    }

    private static void AssertListed(IEnumerable<string> lines)
    {
        var (markers, ids) = Run(lines);
        foreach (var n in Listed)
            Assert.True(markers.Where(m => m.Name == n).All(m => ids.Contains(m.Id)), $"{n} should be on the list");
        foreach (var n in NotListed)
            Assert.True(markers.Where(m => m.Name == n).All(m => !ids.Contains(m.Id)), $"{n} should be crossed out");
        Assert.Equal(Listed.Length, markers.Count(m => ids.Contains(m.Id)));
    }

    [Fact]
    public void Factory_scav_screenshot_marks_gate3_and_the_other_two_only() => AssertListed(ScreenshotLines);

    [Fact]
    public void Factory_scav_side_still_marks_all_three()
    {
        var factory = Fx.Maps.ByNormalizedName("factory")!;
        var markers = ExtractFilter.For(factory, PlayerSide.Scav, includeTransits: false);
        var ids = ExitListMatcher.MatchLines(ScreenshotLines, markers.Select(m => (m.Id, m.Name))).Select(m => m.ExtractId).ToHashSet();
        foreach (var n in Listed)
            Assert.True(markers.Where(m => m.Name == n).All(m => ids.Contains(m.Id)), $"{n} should be on the Scav list");
        Assert.DoesNotContain(markers, m => m.Name is "Gate 0" or "Gate 2" or "Cellars" or "Med Tent Gate");
    }

    [Theory]
    [InlineData("EXIT01 Gate 3")]
    [InlineData("EXIT 01 Gate 3")]
    [InlineData("EXITO1 Gate 3")]
    [InlineData("EX1T01 Gate 3")]
    [InlineData("EXI701 Gate 3")]
    [InlineData("EXIT01Gate 3")]
    [InlineData("Find an extraction point EXIT01 Gate 3")]
    [InlineData("Find an extraction point 0:19:49 EXIT01 Gate 3")]
    public void Gate3_variants_match_only_gate3(string line)
    {
        var (markers, ids) = Run(new[] { line });
        Assert.True(markers.Where(m => m.Name == "Gate 3").All(m => ids.Contains(m.Id)), $"{line} should match Gate 3");
        foreach (var n in NotListed)
            Assert.True(markers.Where(m => m.Name == n).All(m => !ids.Contains(m.Id)), $"{line} must not match {n}");
    }

    [Theory]
    [InlineData("EXIT01 Gate 3", "Gate 3")]
    [InlineData("EXIT 01 D-2", "D-2")]
    [InlineData("EXIT01D-2", "D-2")]
    [InlineData("EXFIL01 D-2", "D-2")]
    [InlineData("EXIT01 ZB-14", "ZB-14")]
    [InlineData("EXFIL01 ZB-14", "ZB-14")]
    [InlineData("EXITO1 Pier", "Pier")]
    [InlineData("EXIT01 Cliff", "Cliff")]
    [InlineData("EXIT01 Hole", "Hole")]
    [InlineData("EXIT01 RUAF", "RUAF")]
    [InlineData("EXIT01 Cellars", "Cellars")]
    [InlineData("EXFIL02 Camera Bunker Door", "Camera Bunker Door")]
    [InlineData("EXIT03 Office Window", "Office Window")]
    public void Short_names_with_exit_or_exfil_labels_match(string line, string expected)
    {
        var pool = new (string Id, string Name)[]
        {
            ("g3", "Gate 3"), ("g0", "Gate 0"), ("g2", "Gate 2"),
            ("d2", "D-2"), ("zb14", "ZB-14"), ("zb1011", "ZB-1011"),
            ("hole", "Hole"), ("holew", "Hole in the Wall"), ("holef", "Hole in the Fence"),
            ("pier", "Pier"), ("pierb", "Pier Boat"),
            ("cliff", "Cliff"), ("cliffd", "Cliff Descent"),
            ("ruaf", "RUAF"), ("ruafr", "RUAF Roadblock"),
            ("cellars", "Cellars"), ("med", "Med Tent Gate"),
            ("cam", "Camera Bunker Door"), ("off", "Office Window"),
        };
        var ms = ExitListMatcher.MatchLines(new[] { line }, pool);
        var hit = Assert.Single(ms);
        Assert.Equal(expected, hit.ExtractName);
    }

    [Theory]
    [InlineData("EXIT01 Gate 3", "Gate 3")]
    [InlineData("EXIT 01 Gate 3", "Gate 3")]
    [InlineData("EXITO1 Gate 3", "Gate 3")]
    [InlineData("EX1T01 Gate 3", "Gate 3")]
    [InlineData("EXIT01Gate 3", "Gate 3")]
    [InlineData("EXIT01D-2", "D-2")]
    [InlineData("EXIT 01 D-2", "D-2")]
    [InlineData("Find an extraction point 0:19:49", "")]
    [InlineData("Find an extraction point EXIT01 Gate 3", "Gate 3")]
    [InlineData("Exit to Woods", "Exit to Woods")]
    [InlineData("Railway Exfil", "Railway Exfil")]
    [InlineData("EXFIL03 Railway Exfil", "Railway Exfil")]
    public void StripDecorations_strips_exit_and_exfil_labels_but_keeps_real_words(string raw, string expected) =>
        Assert.Equal(expected, ExitListMatcher.StripDecorations(raw));

    [Fact]
    public void Exit_labels_mean_scav_exfil_labels_mean_pmc()
    {
        Assert.Equal(PlayerSide.Scav, ExitListMatcher.InferPlayerSide(ScreenshotLines));
        Assert.Equal(PlayerSide.Pmc, ExitListMatcher.InferPlayerSide(new[] { "Find an extraction point 8:24:47", "EXFIL01 Crossroads", "EXFIL02 Trailer Park" }));
        Assert.Null(ExitListMatcher.InferPlayerSide(new[] { "Exit to Woods", "Railway Exfil", "Gate 3" }));
        Assert.Null(ExitListMatcher.InferPlayerSide(new[] { "EXIT01 Gate 3", "EXFIL02 Camera Bunker Door" }));
        Assert.Equal(PlayerSide.Scav, ExitListMatcher.InferPlayerSide(new[] { "EXITO1 Gate 3", "EXIT 02 Camera Bunker Door" }));
        Assert.Equal(PlayerSide.Pmc, ExitListMatcher.InferPlayerSide(new[] { "EXFILOL Crossroads" }));
    }

    [Fact]
    public void Auto_in_pve_hides_pmc_exits_once_exit_labels_identify_a_scav_raid()
    {
        var factory = Fx.Maps.ByNormalizedName("factory")!;
        var all = ExtractFilter.For(factory, side: null, includeTransits: false);
        var ids = ExitListMatcher.MatchLines(ScreenshotLines, all.Select(m => (m.Id, m.Name))).Select(m => m.ExtractId).ToHashSet();
        var side = ExitListMatcher.InferPlayerSide(ScreenshotLines);
        Assert.Equal(PlayerSide.Scav, side);
        var shown = ExtractFilter.For(factory, side, includeTransits: true);
        foreach (var n in Listed)
            Assert.Contains(shown, m => m.Name == n && ids.Contains(m.Id));
        foreach (var n in NotListed)
            Assert.DoesNotContain(shown, m => m.Name == n);
        Assert.Contains(shown, m => m.Kind == ExtractKind.Transit && m.Name == "Transit to Woods");
    }
}

public class ExitListTriggerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Single_tap_does_not_start_a_read()
    {
        var t = new ExitListTrigger();
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0, down: true, latched: true, busy: false));
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0.AddMilliseconds(80), down: false, latched: false, busy: false));
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0.AddMilliseconds(600), down: false, latched: false, busy: false));
    }

    [Fact]
    public void Double_tap_within_the_window_starts_a_read()
    {
        var t = new ExitListTrigger();
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0, down: true, latched: true, busy: false));
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0.AddMilliseconds(40), down: false, latched: false, busy: false));
        Assert.Equal(ExitListTrigger.Action.Started, t.Observe(T0.AddMilliseconds(180), down: true, latched: true, busy: false));
    }

    [Fact]
    public void Slow_second_tap_is_a_new_single_not_a_double()
    {
        var t = new ExitListTrigger();
        t.Observe(T0, down: true, latched: true, busy: false);
        t.Observe(T0.AddMilliseconds(40), down: false, latched: false, busy: false);
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0.AddMilliseconds(600), down: true, latched: true, busy: false));
    }

    [Fact]
    public void Latched_tap_between_polls_is_not_missed()
    {
        var t = new ExitListTrigger();
        // First tap fully between polls: never observed down, only the latch bit.
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0, down: false, latched: true, busy: false));
        Assert.Equal(ExitListTrigger.Action.Started, t.Observe(T0.AddMilliseconds(120), down: false, latched: true, busy: false));
    }

    [Fact]
    public void Holding_O_is_only_one_press()
    {
        var t = new ExitListTrigger();
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0, down: true, latched: true, busy: false));
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0.AddMilliseconds(16), down: true, latched: false, busy: false));
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0.AddMilliseconds(200), down: true, latched: false, busy: false));
    }

    [Fact]
    public void Second_double_tap_while_busy_retriggers_instead_of_being_ignored()
    {
        var t = new ExitListTrigger();
        t.Observe(T0, down: true, latched: true, busy: false);
        t.Observe(T0.AddMilliseconds(40), down: false, latched: false, busy: false);
        Assert.Equal(ExitListTrigger.Action.Started, t.Observe(T0.AddMilliseconds(150), down: true, latched: true, busy: false));
        t.Observe(T0.AddMilliseconds(180), down: false, latched: false, busy: true);
        t.Observe(T0.AddMilliseconds(400), down: true, latched: true, busy: true);
        t.Observe(T0.AddMilliseconds(430), down: false, latched: false, busy: true);
        Assert.Equal(ExitListTrigger.Action.Retrigger, t.Observe(T0.AddMilliseconds(550), down: true, latched: true, busy: true));
    }

    [Fact]
    public void Single_tap_does_not_block_a_double_tap_that_follows()
    {
        var t = new ExitListTrigger();
        // Isolated single O (raid timer), then a real double-tap after the window expires.
        t.Observe(T0, down: true, latched: true, busy: false);
        t.Observe(T0.AddMilliseconds(40), down: false, latched: false, busy: false);
        Assert.Equal(ExitListTrigger.Action.None, t.Observe(T0.AddMilliseconds(700), down: true, latched: true, busy: false));
        t.Observe(T0.AddMilliseconds(740), down: false, latched: false, busy: false);
        Assert.Equal(ExitListTrigger.Action.Started, t.Observe(T0.AddMilliseconds(880), down: true, latched: true, busy: false));
    }
}
