using TarkovOverlay.Maps.Local;
using TarkovOverlay.Maps.Local.Generator;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>Terminal, Icebreaker and The Labyrinth in the HD map generator and local map discovery.</summary>
public class NewGeneratorMapsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-newmaps-" + Guid.NewGuid().ToString("N"));
    public NewGeneratorMapsTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private MapGeneratorOptions Options(MapGeneratorQuality q)
    {
        var tools = Path.Combine(_root, "mapgen");
        Directory.CreateDirectory(Path.Combine(tools, "borders"));
        return new MapGeneratorOptions { EftDataFolder = Path.Combine(_root, "game"), OutputFolder = Path.Combine(_root, "out"), ToolsFolder = tools, Quality = q };
    }

    private static string? After(IReadOnlyList<string> args, string flag)
    {
        var i = args.ToList().IndexOf(flag);
        return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
    }

    [Fact]
    public void Labyrinth_high_is_80_everywhere()
    {
        // The runner generates normalized catalog ids (NormalizeSelection), so aliases resolve to "the-labyrinth" first.
        var a = MapGeneratorCommandBuilder.Render("python", Options(MapGeneratorQuality.High), "the-labyrinth").Arguments;
        Assert.Equal("80", After(a, "--detail-ppm"));
        Assert.DoesNotContain("--surface-ppm", a);
        Assert.Contains("--no-border-cull", a);
        Assert.Equal("the-labyrinth_topdown", After(a, "--prefix"));
    }

    [Theory]
    [InlineData(MapGeneratorQuality.Balanced, "50")]
    [InlineData(MapGeneratorQuality.Fast, "32")]
    public void Labyrinth_lower_presets_stay_sharper_than_other_small_maps(MapGeneratorQuality q, string expected)
    {
        var a = MapGeneratorCommandBuilder.Render("python", Options(q), "the-labyrinth").Arguments;
        Assert.Equal(expected, After(a, "--detail-ppm"));
        Assert.DoesNotContain("--surface-ppm", a);
    }

    [Fact]
    public void Icebreaker_high_is_50_everywhere()
    {
        var a = MapGeneratorCommandBuilder.Render("python", Options(MapGeneratorQuality.High), "icebreaker").Arguments;
        Assert.Equal("50", After(a, "--detail-ppm"));
        Assert.DoesNotContain("--surface-ppm", a);
        Assert.Contains("--no-border-cull", a);
        Assert.Equal("icebreaker", After(MapGeneratorCommandBuilder.Extract("python", Options(MapGeneratorQuality.High), "icebreaker").Arguments, "--map"));
    }

    [Fact]
    public void Terminal_high_is_25_outside_and_50_inside()
    {
        var o = Options(MapGeneratorQuality.High);
        var a = MapGeneratorCommandBuilder.Render("python", o, "terminal").Arguments;
        Assert.Equal("50", After(a, "--detail-ppm"));
        Assert.Equal("25", After(a, "--surface-ppm"));
        Assert.Contains("--no-border-cull", a);
        Assert.Equal("terminal", After(MapGeneratorCommandBuilder.Extract("python", o, "terminal").Arguments, "--map"));
    }

    [Fact]
    public void Extract_uses_the_labyrinth_map_id()
    {
        var a = MapGeneratorCommandBuilder.Extract("python", Options(MapGeneratorQuality.High), "the-labyrinth").Arguments;
        Assert.Equal("the-labyrinth", After(a, "--map"));
    }

    [Theory]
    [InlineData("labyrinth", "the-labyrinth")]
    [InlineData("Labyrinth", "the-labyrinth")]
    [InlineData("the_labyrinth", "the-labyrinth")]
    [InlineData("the-labyrinth", "the-labyrinth")]
    [InlineData("The Labyrinth", "the-labyrinth")]
    [InlineData("icebreaker", "icebreaker")]
    [InlineData("Icebreaker", "icebreaker")]
    [InlineData("terminal", "terminal")]
    [InlineData("Terminal", "terminal")]
    public void Discovery_canonical_ids(string name, string expected)
    {
        Assert.Equal(expected, LocalMapDiscovery.Canonical(name));
        Assert.Equal(expected, LocalMapDiscovery.OverlayKey(name));
        Assert.Contains(expected, LocalMapDiscovery.Maps);
    }

    [Fact]
    public void Selection_keeps_catalog_order_and_normalizes_labyrinth()
    {
        var sel = MapGeneratorCommandBuilder.NormalizeSelection(new[] { "labyrinth", "terminal", "icebreaker", "the_labyrinth" });
        Assert.Equal(new[] { "terminal", "icebreaker", "the-labyrinth" }, sel);
    }
}
