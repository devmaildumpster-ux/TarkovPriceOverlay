using TarkovOverlay.Maps.Local.Generator;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class MapGeneratorTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "mapgen-tests-" + Guid.NewGuid().ToString("N"));

    public MapGeneratorTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    [Fact]
    public void Catalog_HasAllFourteenMaps_WithHqTiers()
    {
        var ids = MapGeneratorCatalog.Maps.Select(m => m.Id).ToArray();
        Assert.Equal(14, ids.Length);
        Assert.Equal(14, ids.Distinct().Count());
        foreach (var id in new[] { "woods", "factory", "labs", "groundzero", "customs", "interchange", "reserve", "shoreline", "lighthouse", "endoftheline", "streets", "terminal", "icebreaker", "the-labyrinth" })
            Assert.Contains(id, ids);
        foreach (var id in new[] { "labs", "factory", "groundzero" }) Assert.Equal(50, MapGeneratorCatalog.Find(id)!.DetailPixelsPerMetre(MapGeneratorQuality.High));
        // High: every map's interior/underground floors at 50 px/m.
        foreach (var m in MapGeneratorCatalog.Maps.Where(m => m.Id != "the-labyrinth")) Assert.Equal(50, m.DetailPixelsPerMetre(MapGeneratorQuality.High));
        // The Labyrinth is extra sharp on High so trap locations stay readable.
        Assert.Equal(80, MapGeneratorCatalog.Find("the-labyrinth")!.DetailPixelsPerMetre(MapGeneratorQuality.High));
    }

    [Theory]
    [InlineData("labs", MapGeneratorQuality.Balanced, 32)]
    [InlineData("customs", MapGeneratorQuality.Balanced, 24)]
    [InlineData("woods", MapGeneratorQuality.Balanced, 16)]
    [InlineData("labs", MapGeneratorQuality.Fast, 16)]
    [InlineData("customs", MapGeneratorQuality.Fast, 16)]
    [InlineData("woods", MapGeneratorQuality.Fast, 16)]
    public void Catalog_QualityPresets(string id, MapGeneratorQuality q, double expected) =>
        Assert.Equal(expected, MapGeneratorCatalog.Find(id)!.DetailPixelsPerMetre(q));

    [Fact]
    public void Catalog_AliasesAndBorders()
    {
        Assert.Equal("endoftheline", MapGeneratorCatalog.Find("end-of-the-line")!.Id);
        Assert.Equal("labs", MapGeneratorCatalog.Find("the-lab")!.Id);
        Assert.Equal("terminal", MapGeneratorCatalog.Find("terminal")!.Id);
        Assert.Equal("icebreaker", MapGeneratorCatalog.Find("icebreaker")!.Id);
        Assert.Equal("the-labyrinth", MapGeneratorCatalog.Find("labyrinth")!.Id);
        Assert.Equal("the-labyrinth", MapGeneratorCatalog.Find("the_labyrinth")!.Id);
        Assert.False(MapGeneratorCatalog.Find("endoftheline")!.HasBorderFile);
        Assert.False(MapGeneratorCatalog.Find("labs")!.UseBorderCull);
        Assert.True(MapGeneratorCatalog.Find("woods")!.UseBorderCull);
    }

    [Fact]
    public void Status_DetectsTiledLegacyAndMissing()
    {
        var woods = Path.Combine(_tmp, "woods");
        var customs = Path.Combine(_tmp, "customs");
        Directory.CreateDirectory(woods);
        Directory.CreateDirectory(customs);
        File.WriteAllText(Path.Combine(woods, "woods_tiles.json"), "{}");
        File.WriteAllText(Path.Combine(woods, "woods_topdown_8192_registration.json"), "{}");
        File.WriteAllText(Path.Combine(customs, "customs_topdown_8192_registration.json"), "{}");

        Assert.Equal(MapGenerationStatus.ReadyTiled, MapGeneratorCatalog.Status(_tmp, "woods"));
        Assert.Equal(MapGenerationStatus.Legacy8K, MapGeneratorCatalog.Status(_tmp, "customs"));
        Assert.Equal(MapGenerationStatus.NotGenerated, MapGeneratorCatalog.Status(_tmp, "labs"));
        Assert.Equal(MapGenerationStatus.NotGenerated, MapGeneratorCatalog.Status(null, "woods"));
        Assert.Equal(MapGenerationStatus.NotGenerated, MapGeneratorCatalog.Status(Path.Combine(_tmp, "missing"), "woods"));
        Assert.Equal("Ready (tiled)", MapGeneratorCatalog.StatusLabel(MapGenerationStatus.ReadyTiled));
        Assert.Equal("Legacy 8K", MapGeneratorCatalog.StatusLabel(MapGenerationStatus.Legacy8K));
        Assert.Equal("Not generated", MapGeneratorCatalog.StatusLabel(MapGenerationStatus.NotGenerated));
    }

    [Fact]
    public void ProgressParser_ParsesProgressLines()
    {
        var p = MapGeneratorProgressParser.Parse("@@PROGRESS|tiles|142|380|floor 2: 142 / 380 tiles");
        Assert.NotNull(p);
        Assert.Equal("tiles", p!.Phase);
        Assert.Equal(142, p.Done);
        Assert.Equal(380, p.Total);
        Assert.Equal(142.0 / 380.0, p.Fraction, 6);
        Assert.Equal("floor 2: 142 / 380 tiles", p.Detail);

        var e = MapGeneratorProgressParser.Parse("  @@PROGRESS|extract|18|46|scene 19/46: level3  ");
        Assert.Equal(18, e!.Done);
        Assert.Equal(46, e.Total);
    }

    [Theory]
    [InlineData("Rendered surface out.png (8192x8192) in 3.1s")]
    [InlineData("")]
    [InlineData("@@PROGRESS|tiles|x|380|bad")]
    [InlineData("@@PROGRESS|tiles")]
    [InlineData(null)]
    public void ProgressParser_IgnoresOtherLines(string? line) => Assert.Null(MapGeneratorProgressParser.Parse(line));

    [Fact]
    public void ProgressParser_HandlesZeroTotalAndOverflow()
    {
        Assert.Equal(0, MapGeneratorProgressParser.Parse("@@PROGRESS|tiles|0|0|none")!.Fraction);
        Assert.Equal(1, MapGeneratorProgressParser.Parse("@@PROGRESS|tiles|9|4|over")!.Fraction);
        Assert.True(MapGeneratorProgressParser.IsProgressLine("@@PROGRESS|done|1|1|ok"));
        Assert.False(MapGeneratorProgressParser.IsProgressLine("hello"));
    }

    private MapGeneratorOptions Options()
    {
        var tools = Path.Combine(_tmp, "mapgen");
        Directory.CreateDirectory(Path.Combine(tools, "borders"));
        foreach (var b in new[] { "woods", "customs", "labs", "factory" }) File.WriteAllText(Path.Combine(tools, "borders", b + ".json"), "[]");
        return new MapGeneratorOptions { EftDataFolder = Path.Combine(_tmp, "game", "EscapeFromTarkov_Data"), OutputFolder = Path.Combine(_tmp, "out"), ToolsFolder = tools };
    }

    private static string? After(IReadOnlyList<string> args, string flag)
    {
        var i = args.ToList().IndexOf(flag);
        return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
    }

    [Fact]
    public void CommandBuilder_ExtractArguments()
    {
        var o = Options();
        var cmd = MapGeneratorCommandBuilder.Extract("python", o, "customs");
        Assert.Equal("python", cmd.FileName);
        Assert.Contains(Path.Combine(o.ToolsFolder, "extract_map.py"), cmd.Arguments);
        Assert.Equal(o.EftDataFolder, After(cmd.Arguments, "--eft-data"));
        Assert.Equal("customs", After(cmd.Arguments, "--map"));
        Assert.Equal(Path.Combine(o.OutputFolder, "cache", "customs"), After(cmd.Arguments, "--out"));
        Assert.Equal("2048", After(cmd.Arguments, "--tex-max"));
    }

    [Fact]
    public void CommandBuilder_RenderArguments_HqDefaults()
    {
        var o = Options();
        var cmd = MapGeneratorCommandBuilder.Render("python", o, "woods");
        var a = cmd.Arguments;
        Assert.Contains(Path.Combine(o.ToolsFolder, "render_map.py"), a);
        Assert.Equal(Path.Combine(o.OutputFolder, "cache", "woods"), After(a, "--cache"));
        Assert.Equal(Path.Combine(o.OutputFolder, "woods"), After(a, "--out"));
        Assert.Equal("woods_topdown", After(a, "--prefix"));
        Assert.Equal("auto", After(a, "--layers"));
        Assert.Contains("--tiles", a);
        Assert.Equal("512", After(a, "--tile-size"));
        Assert.Equal("50", After(a, "--detail-ppm"));
        Assert.Equal("25", After(a, "--surface-ppm"));
        Assert.Equal("4", After(a, "--msaa"));
        Assert.Equal("8", After(a, "--anisotropy"));
        Assert.Equal(Path.Combine(o.ToolsFolder, "borders", "woods.json"), After(a, "--borders"));
        Assert.DoesNotContain("--no-border-cull", a);

        Assert.Equal("50", After(MapGeneratorCommandBuilder.Render("python", o, "factory").Arguments, "--detail-ppm"));
        Assert.Equal("50", After(MapGeneratorCommandBuilder.Render("python", o, "customs").Arguments, "--detail-ppm"));
        o.Quality = MapGeneratorQuality.Fast;
        Assert.Equal("16", After(MapGeneratorCommandBuilder.Render("python", o, "factory").Arguments, "--detail-ppm"));
    }

    [Fact]
    public void CommandBuilder_NoBorderCullForLabsAndEndOfTheLine()
    {
        var o = Options();
        var labs = MapGeneratorCommandBuilder.Render("python", o, "labs").Arguments;
        Assert.Contains("--no-border-cull", labs);
        Assert.DoesNotContain("--borders", labs);
        var eol = MapGeneratorCommandBuilder.Render("python", o, "endoftheline").Arguments;
        Assert.Contains("--no-border-cull", eol);
        // Border file missing for a map that would use it: fall back to no culling rather than a bad path.
        var shoreline = MapGeneratorCommandBuilder.Render("python", o, "shoreline").Arguments;
        Assert.Contains("--no-border-cull", shoreline);
    }

    [Fact]
    public void CommandBuilder_CustomCacheFolder_AndSelectionOrder()
    {
        var o = Options();
        o.CacheFolder = Path.Combine(_tmp, "scratch");
        Assert.Equal(Path.Combine(_tmp, "scratch", "woods"), After(MapGeneratorCommandBuilder.Extract("python", o, "woods").Arguments, "--out"));
        Assert.Equal(new[] { "labs", "customs", "woods" }, MapGeneratorCommandBuilder.NormalizeSelection(new[] { "woods", "Customs", "labs", "woods", "nope" }));
        Assert.True(o.CleanCacheAfterEachMap);
    }

    [Fact]
    public void InstallDetector_ResolvesDataFolderFromInstallOrDataFolder()
    {
        var install = Path.Combine(_tmp, "Escape from Tarkov");
        var data = Path.Combine(install, "EscapeFromTarkov_Data");
        Directory.CreateDirectory(data);
        Assert.Null(TarkovInstallDetector.ResolveDataFolder(install));
        File.WriteAllText(Path.Combine(data, "globalgamemanagers"), "");
        Assert.Equal(Path.GetFullPath(data), TarkovInstallDetector.ResolveDataFolder(install));
        Assert.Equal(Path.GetFullPath(data), TarkovInstallDetector.ResolveDataFolder(data));
        Assert.Equal(Path.GetFullPath(data), TarkovInstallDetector.ResolveDataFolder("\"" + install + "\""));
        File.WriteAllText(Path.Combine(install, "EscapeFromTarkov.exe"), "");
        Assert.Equal(Path.GetFullPath(data), TarkovInstallDetector.ResolveDataFolder(Path.Combine(install, "EscapeFromTarkov.exe")));
        Assert.Null(TarkovInstallDetector.ResolveDataFolder(Path.Combine(_tmp, "nowhere")));
        Assert.Null(TarkovInstallDetector.ResolveDataFolder(""));
        Assert.Null(TarkovInstallDetector.ResolveDataFolder(null));
    }

    [Fact]
    public void InstallDetector_DetectUsesConfiguredFolder_AndIsSafeEverywhere()
    {
        var install = Path.Combine(_tmp, "Game");
        var data = Path.Combine(install, "EscapeFromTarkov_Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "globalgamemanagers"), "");
        Assert.Equal(Path.GetFullPath(data), TarkovInstallDetector.Detect(install));
        var ex = Record.Exception(() => TarkovInstallDetector.Detect(Path.Combine(_tmp, "missing")));
        Assert.Null(ex);
    }

    [Fact]
    public void Runner_FindsToolsFolder()
    {
        var o = Options();
        Assert.Null(MapGeneratorRunner.FindToolsFolder(_tmp));
        File.WriteAllText(Path.Combine(o.ToolsFolder, "extract_map.py"), "");
        File.WriteAllText(Path.Combine(o.ToolsFolder, "render_map.py"), "");
        Assert.Equal(o.ToolsFolder, MapGeneratorRunner.FindToolsFolder(_tmp));
    }
    [Fact]
    public void DefaultOutput_PrefersConfiguredFolder_ThenGameDrive_ThenMostFreeSpace()
    {
        var drives = new[]
        {
            new MapGeneratorCatalog.OutputDrive(@"C:\", 10),
            new MapGeneratorCatalog.OutputDrive(@"D:\", 500),
            new MapGeneratorCatalog.OutputDrive(@"E:\", 200),
        };
        Assert.Equal(@"E:\MyMaps", MapGeneratorCatalog.ChooseOutputFolder(@"E:\MyMaps", @"G:\Games\EscapeFromTarkov_Data", drives));
        Assert.Equal(@"G:\TarkovPriceOverlay-Maps", MapGeneratorCatalog.ChooseOutputFolder(null, @"G:\Games\EscapeFromTarkov_Data", drives));
        Assert.Equal(@"G:\TarkovPriceOverlay-Maps", MapGeneratorCatalog.ChooseOutputFolder("  ", @"g:\Games\EscapeFromTarkov_Data", drives));
        Assert.Equal(@"D:\TarkovPriceOverlay-Maps", MapGeneratorCatalog.ChooseOutputFolder(null, null, drives));
        Assert.Equal(@"\\server\share\TarkovPriceOverlay-Maps", MapGeneratorCatalog.ChooseOutputFolder(null, @"\\server\share\Games\EscapeFromTarkov_Data", drives));
        Assert.Equal("", MapGeneratorCatalog.ChooseOutputFolder(null, null, Array.Empty<MapGeneratorCatalog.OutputDrive>()));
    }

    [Fact]
    public void Runner_KeepsCachePythonAndTemporaryFilesInOutputFolder()
    {
        var o = Options();
        var runner = new MapGeneratorRunner(o);
        Assert.Equal(Path.Combine(o.OutputFolder, "cache"), o.EffectiveCacheFolder);
        Assert.Equal(Path.Combine(o.OutputFolder, ".mapgen-venv"), runner.ChooseVenvFolder());
        var psi = new System.Diagnostics.ProcessStartInfo("python");
        runner.ConfigureEnvironment(psi);
        var temp = Path.Combine(o.OutputFolder, "_tmp");
        Assert.Equal(temp, psi.Environment["TEMP"]);
        Assert.Equal(temp, psi.Environment["TMP"]);
        Assert.Equal(temp, psi.Environment["TMPDIR"]);
        Assert.Equal(Path.Combine(temp, "pip-cache"), psi.Environment["PIP_CACHE_DIR"]);
        Assert.True(Directory.Exists(temp));

        o.OutputFolder = Path.Combine(_tmp, "another-output");
        Assert.Equal(Path.Combine(o.OutputFolder, "cache"), o.EffectiveCacheFolder);
        Assert.Equal(Path.Combine(o.OutputFolder, ".mapgen-venv"), runner.ChooseVenvFolder());
        runner.ConfigureEnvironment(psi);
        Assert.Equal(Path.Combine(o.OutputFolder, "_tmp"), psi.Environment["TEMP"]);
    }

    [Fact]
    public void Errors_PickLastPythonExceptionAndTrimPaths()
    {
        var lines = new[]
        {
            "Traceback (most recent call last):",
            @"  File ""C:\Tools\mapgen\extract_map.py"", line 497, in decode_texture",
            "    im.save(out_p)",
            @"OSError: [Errno 24] Too many open files: 'C:\Maps\cache\groundzero\tex\sharedassets476_assets_41.png'",
        };
        Assert.Equal("OSError: [Errno 24] Too many open files: 'sharedassets476_assets_41.png'", MapGeneratorErrors.LastMeaningfulError(lines));
    }

    [Fact]
    public void Errors_UseLastChainedExceptionAndFallBackToLastLine()
    {
        var chained = new[]
        {
            "ValueError: first",
            "",
            "During handling of the above exception, another exception occurred:",
            "",
            "Traceback (most recent call last):",
            @"  File ""/opt/gen/extract_map.py"", line 3, in main",
            "RuntimeError: No BuildSettings scenes found for map 'x' in /games/EscapeFromTarkov_Data",
        };
        Assert.Equal("RuntimeError: No BuildSettings scenes found for map 'x' in EscapeFromTarkov_Data", MapGeneratorErrors.LastMeaningfulError(chained));
        Assert.Equal("MemoryError", MapGeneratorErrors.LastMeaningfulError(new[] { "@@PROGRESS|save|1|3|saved 4 meshes", "MemoryError" }));
        Assert.Equal("something odd happened", MapGeneratorErrors.LastMeaningfulError(new[] { "something odd happened", "   " }));
        Assert.Null(MapGeneratorErrors.LastMeaningfulError(new[] { "Traceback (most recent call last):", "^^^^" }));
        Assert.Equal("a.png -> a.png", MapGeneratorErrors.ShortenPaths(@"\\server\share\maps\a.png -> \\server\share\maps\b\a.png"));
    }

    [Fact]
    public void Eta_ExtractsFromDetailAndComputesFallback()
    {
        Assert.Equal("84.5 tiles/s, ~1m 20s left", MapGeneratorRunner.ExtractEta("floor 1 z4: 1200 / 7682 tiles (84.5 tiles/s, ~1m 20s left)"));
        Assert.Null(MapGeneratorRunner.ExtractEta("surface: 10 / 100 tiles"));
        Assert.Equal("50.0 tiles/s, ~2m 00s left", MapGeneratorRunner.ComputeFallbackEta(500, 6000, 10.0));
        Assert.Null(MapGeneratorRunner.ComputeFallbackEta(3, 100, 1.0));
        var prog = MapGeneratorProgressParser.Parse("@@PROGRESS|tiles|1200|7682|floor 1 z4: 1200 / 7682 tiles (84.5 tiles/s, ~1m 20s left)")!;
        var eta = MapGeneratorRunner.ExtractEta(prog.Detail);
        Assert.Contains("84.5 tiles/s, ~1m 20s left", MapGeneratorRunner.StepText(prog, "Interchange", eta));
    }

    [Fact]
    public void FailureSummary_NamesFailedMapsAndReasons()
    {
        var states = new Dictionary<string, MapRunState> { ["customs"] = MapRunState.Done, ["groundzero"] = MapRunState.Failed, ["factory"] = MapRunState.Failed };
        var errors = new Dictionary<string, string> { ["groundzero"] = "OSError: [Errno 24] Too many open files" };
        var summary = MapGeneratorRunner.FailureSummary(new[] { "customs", "groundzero", "factory" }, states, errors);
        Assert.Equal("Failed: Ground Zero: OSError: [Errno 24] Too many open files; Factory", summary);
    }
}
