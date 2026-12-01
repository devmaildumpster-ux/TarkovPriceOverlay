using System.IO.Compression;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Detection;
using TarkovOverlay.Core.Matching;
using TarkovOverlay.Core.Recognition;
using TarkovOverlay.Tests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace TarkovOverlay.Tests;

/// <summary>
/// 1.6.2: hovering "Obdolbos cocktail injector" (a 1×1 syringe) once produced a "SEVERAL POSSIBLE MATCHES" card with the
/// three 1×1 "(Green)" items (26x75mm flare cartridge / Balaclava / TerraGroup Labs keycard). The icon-text path turned
/// a junk short-name read of the syringe art — or of this overlay's own card — into those candidates although the tooltip
/// text was clean and unrelated. These tests pin the whole class: the black framed tooltip on a dark stash grid must
/// resolve, and no icon read may ever turn that hover into the Green items.
/// FIXTURE KIND: synthetic rendered stash scenes (tools/make_obdolbos_fixtures.py) + the recorded live PvE catalog.
/// </summary>
public class ObdolbosRegressionTests
{
    private const string Name = "Obdolbos cocktail injector";
    private readonly ITestOutputHelper _out;
    public ObdolbosRegressionTests(ITestOutputHelper o) => _out = o;

    private static ItemIndex Index => new CatalogContext(LiveCatalog.Pve, () => LiveCatalog.FetchedAt).Items;

    private sealed record Scene(string File, int CX, int CY, PixelRect Tooltip, PixelRect? Card);

    private static Scene Get(string variant)
    {
        var row = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "fixtures", "obdolbos", "manifest.tsv")).Skip(1)
            .Select(l => l.Split('\t')).Single(p => p[0] == variant + ".ppm.gz");
        int N(int i) => int.Parse(row[i]);
        return new Scene(row[0], N(1), N(2), new PixelRect(N(3), N(4), N(5), N(6)), N(9) > 0 ? new PixelRect(N(7), N(8), N(9), N(10)) : null);
    }

    private static RgbImage Load(string file)
    {
        using var gz = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "obdolbos", file)), CompressionMode.Decompress);
        return Ppm.Read(gz);
    }

    private static bool AnyGreen(MatchResult r) =>
        r.Items.Concat(r.Alternatives).Any(i => i.Name.Contains("(Green)", StringComparison.OrdinalIgnoreCase));

    // ---------------- string level: the icon text can never create the Green card ----------------

    [Fact]
    public void TheGreenCatalogEntries_AreWhatTheOldPathProduced()
    {
        var green = Index.ExactShort("Green").Select(i => i.Name).ToList();
        _out.WriteLine(string.Join(" | ", green));
        Assert.Contains("26x75mm flare cartridge (Green)", green);
        Assert.Contains("Balaclava (Green)", green);
        Assert.Contains("TerraGroup Labs keycard (Green)", green);
    }

    [Theory]
    [InlineData("Green")]
    [InlineData("green")]
    [InlineData("Gren")]
    [InlineData("Greon")]
    [InlineData("Greeen")]
    [InlineData("Green 3")]
    [InlineData("Gree")]
    public void ReadableUnrelatedTooltip_IsNeverOverriddenByAnIconShortName(string junk)
    {
        // The tooltip read was clean ("Obdolbos cocktail injector") but is not unique/verified in this scenario
        // (no candidates): a short name off the icon must not create a card for unrelated items.
        var tip = MatchResult.NoMatch(Name);
        var after = IconShortNameTiebreaker.Apply(Index, tip, new[] { junk }, out var notes);
        _out.WriteLine($"{junk}: {after.Kind} [{notes}]");
        Assert.False(AnyGreen(after));
        Assert.Equal(MatchKind.None, after.Kind);
    }

    [Fact]
    public void RealObdolbosTooltip_StaysVerified_WhateverTheIconSays()
    {
        var tip = Index.Match(Name);
        Assert.Equal(MatchKind.Verified, tip.Kind);
        Assert.Equal(Name, tip.Single!.Name);
        foreach (var junk in new[] { "Green", "Gren", "Balaclava", "Adrenalin", "7N1" })
        {
            var after = IconShortNameTiebreaker.Apply(Index, tip, new[] { junk });
            Assert.Equal(tip, after);
        }
    }

    [Fact]
    public void GarbledObdolbosTooltip_IgnoresGreenBecauseItIsOutsideTheCandidates()
    {
        foreach (var garbled in new[] { "Obdolbos cocktai1 injecfor", "Obdo1bos cocktail inject", "Obdolbos cocktall Injector" })
        {
            var tip = Index.Match(garbled);
            var after = IconShortNameTiebreaker.Apply(Index, tip, new[] { "Green", "Gren" });
            _out.WriteLine($"{garbled}: {tip.Kind} → {after.Kind} {string.Join(",", after.Items.Select(i => i.Name))}");
            Assert.False(AnyGreen(after));
        }
    }

    [Fact]
    public void NoLegibleTooltipText_StillLetsAUniqueIconShortNameResolve()
    {
        var after = IconShortNameTiebreaker.Apply(Index, MatchResult.NoMatch(""), new[] { "Awl" });
        Assert.Equal(MatchKind.Verified, after.Kind);
        Assert.Equal("Awl", after.Single!.Name);
        // and a plausible (garbled but related) tooltip still lets "Green" narrow to the Balaclava family
        var related = IconShortNameTiebreaker.Apply(Index, MatchResult.NoMatch("Balaclava (Gren)"), new[] { "Green" });
        Assert.Equal(MatchKind.Several, related.Kind);
        Assert.True(AnyGreen(related));
    }

    [Theory]
    [InlineData("|\\/~-")]
    [InlineData("-- ,,")]
    [InlineData("llll")]
    [InlineData("a")]
    [InlineData("")]
    public void IconLabelCleaner_RejectsArtNoise(string noise) => Assert.Null(IconShortNameReader.Clean(noise));

    [Theory]
    [InlineData("M995")]
    [InlineData("7N1")]
    [InlineData("eTG-c")]
    [InlineData("AI-2")]
    [InlineData("Obdolbos")]
    public void IconLabelCleaner_KeepsRealShortNames(string label) => Assert.NotNull(IconShortNameReader.Clean(label));

    // ---------------- pixel level: black framed tooltip on a dark stash grid ----------------

    [Theory]
    [InlineData("topright")]
    [InlineData("belowright")]
    public void Detector_FindsTheBlackFramedTooltip_OnTheDarkStashGrid(string variant)
    {
        var s = Get(variant);
        var det = TooltipDetector.Detect(Load(s.File), s.CX, s.CY, 1.0, wideRetry: false);
        Assert.Equal(DetectionStatus.Found, det.Status);
        var box = det.Best!.Interior;
        _out.WriteLine($"{variant}: {box} reason {det.Best.Reason} (tooltip {s.Tooltip})");
        Assert.True(Math.Abs(box.X - s.Tooltip.X) <= 3 && Math.Abs(box.Y - s.Tooltip.Y) <= 3, $"box {box} vs {s.Tooltip}");
        Assert.InRange(box.Width, s.Tooltip.Width - 6, s.Tooltip.Width + 6);
        Assert.InRange(box.Height, s.Tooltip.Height - 6, s.Tooltip.Height + 6);
    }

    [Fact]
    public async Task OwnCardTouchingTheTooltip_NeverMakesAStashCellTheTooltip_AndNeverYieldsGreen()
    {
        // Before 1.6.2 this scene (the overlay's own SEVERAL card overlapping the tooltip's bottom border, so the tooltip
        // merges into one oversized dark blob) accepted the grid cell left of the hovered one — grey grid lines as the
        // "frame", a neighbouring short-name label as the "title" — and OCR'd that instead of the tooltip.
        var s = Get("card");
        var img = Load(s.File);
        var det = TooltipDetector.Detect(img, s.CX, s.CY, 1.0, wideRetry: false);
        _out.WriteLine($"{det.Status} {det.Best?.Interior} | {string.Join("; ", det.Considered.Select(c => $"{c.Interior} {c.Accepted} {c.Reason}"))}");
        Assert.DoesNotContain(det.Considered, c => c.Accepted && c.Interior.Width is >= 54 and <= 80 && c.Interior.Height is >= 54 and <= 80);
        if (det.Status == DetectionStatus.Found)
            Assert.True(Math.Abs(det.Best!.Interior.X - s.Tooltip.X) <= 3 && Math.Abs(det.Best.Interior.Y - s.Tooltip.Y) <= 3, $"box {det.Best.Interior}");
        else
            Assert.Null(det.Best); // "no tooltip": LookupController waits 140 ms and captures again, once the card is really gone

        // and with the card region blanked, the icon labels are never card words
        var engine = TesseractTests.Engine.Value;
        if (engine == null) return;
        var cell = HighlightedCellLocator.Locate(img, s.CX, s.CY, s.Tooltip, 1080);
        var icon = await new IconShortNameReader(engine).ReadAsync(img, s.CX, s.CY, s.Tooltip, 1080, default, cell, new[] { s.Card!.Value });
        _out.WriteLine($"icon [{string.Join(" | ", icon.Texts)}] {icon.Note}");
        Assert.False(AnyGreen(IconShortNameTiebreaker.Apply(Index, MatchResult.NoMatch(Name), icon.Texts)));
    }

    [Theory]
    [InlineData("topright")]
    [InlineData("belowright")]
    public async Task FullPipeline_ResolvesObdolbos_AndNeverProducesGreen(string variant)
    {
        var engine = TesseractTests.Engine.Value;
        if (engine == null) { _out.WriteLine("Tesseract native runtime unavailable; OCR half skipped."); return; }
        var s = Get(variant);
        var img = Load(s.File);
        var index = Index;

        var det = TooltipDetector.Detect(img, s.CX, s.CY, 1.0, wideRetry: false);
        Assert.Equal(DetectionStatus.Found, det.Status);
        var panel = TooltipDetector.CropPanel(img, det.Best!.TitlePanel, s.CX, s.CY, 1.0);
        var outcome = await new HoverRecognizer(null, engine).RecognizeAsync(panel, index, default, det.Best.TitleLines);
        _out.WriteLine($"{variant}: tooltip → {outcome.Result.Kind} {outcome.Result.Single?.Name}");
        Assert.Equal(MatchKind.Verified, outcome.Result.Kind);
        Assert.Equal(Name, outcome.Result.Single!.Name);

        // the rest of the lookup (what LookupController runs for a non-verified tooltip) must also stay clean,
        // including reading the icon with and without this overlay's own card blanked out
        var cell = HighlightedCellLocator.Locate(img, s.CX, s.CY, det.Best.Interior, 1080);
        _out.WriteLine($"cell {cell?.Bounds} {cell?.CellsWide}x{cell?.CellsTall}");
        var reader = new IconShortNameReader(engine);
        foreach (var ignore in new IReadOnlyList<PixelRect>?[] { null, s.Card is { } c ? new[] { c } : null })
        {
            var icon = await reader.ReadAsync(img, s.CX, s.CY, det.Best.Interior, 1080, default, cell, ignore);
            _out.WriteLine($"icon [{string.Join(" | ", icon.Texts)}] {icon.Note}");
            foreach (var t in icon.Texts) Assert.DoesNotContain("green", t, StringComparison.OrdinalIgnoreCase);
            // worst case for the old code: a failed tooltip read (no candidates) plus this icon text
            var worst = IconShortNameTiebreaker.Apply(index, MatchResult.NoMatch(Name), icon.Texts);
            Assert.False(AnyGreen(worst));
            Assert.False(AnyGreen(IconShortNameTiebreaker.Apply(index, outcome.Result, icon.Texts)));
        }
    }

    [Fact]
    public void BrightSyringeArt_WithoutALabel_IsNotHandedToOcrAsLettering()
    {
        var s = Get("art");
        var img = Load(s.File);
        var cell = HighlightedCellLocator.Locate(img, s.CX, s.CY, s.Tooltip, 1080);
        var loc = cell != null
            ? IconShortNameLocator.LocateInCell(img, cell.Bounds, cell.Pitch, s.Tooltip)
            : IconShortNameLocator.Locate(img, s.CX, s.CY, s.Tooltip, StackCountLocator.NominalPitch(1080));
        _out.WriteLine($"cell {cell?.Bounds}: ok={loc.Ok} bands={loc.Bands.Count} {loc.Note}");
        Assert.False(loc.Ok);
    }

    [Fact]
    public void OwnCardRegion_CanBeBlankedOutOfTheCapture()
    {
        var s = Get("card");
        var img = Load(s.File);
        var blanked = IconShortNameReader.Blank(img, new[] { s.Card!.Value });
        Assert.NotSame(img, blanked);
        var (r, g, b) = blanked.Get(s.Card.Value.X + 40, s.Card.Value.Y + 40);
        Assert.Equal((20, 20, 20), ((int)r, (int)g, (int)b));
        Assert.Same(img, IconShortNameReader.Blank(img, null)); // untouched when there is nothing to blank
    }
}
