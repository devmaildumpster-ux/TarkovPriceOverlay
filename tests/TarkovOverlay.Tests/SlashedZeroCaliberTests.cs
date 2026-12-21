using TarkovOverlay.Core.Matching;
using TarkovOverlay.Core.Recognition;
using TarkovOverlay.Tests.Fixtures;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>
/// 1.8.2: "VSS/VAL 9x39 SR3M.130 30-round magazine" was shown as POSSIBLE MATCH. Windows OCR read the slashed zeros
/// as Ø (repaired already) and the caliber "9" as "g" ("gx39"); Tesseract read the slashed zeros as "@", which was
/// dropped. "g" folds to 6, so the digits looked different and even a 1-character-off read stayed PossibleWeak.
/// </summary>
public class SlashedZeroCaliberTests
{
    private const string Sr3m = "VSS/VAL 9x39 SR3M.130 30-round magazine";
    private static readonly Lazy<ItemIndex> Idx = new(() => new ItemIndex(LiveCatalog.Pve.Items.Values));

    private static MatchResult M(string read) => Idx.Value.MatchLines(read.Split(" / ").Select(s => s.Trim()).ToList(), 2);

    [Theory]
    [InlineData("VS/VAL gx39 SR3M13Ø 3Ø-round / magazine", MatchKind.PossibleStrong)] // also lost an S: stays a suggestion
    [InlineData("VSS/VAL gx39 SR3M13Ø 3Ø-round / magazine", MatchKind.Verified)]
    [InlineData("VSS/VAL 9x39 SR3M.13@ 3@-round / magazine", MatchKind.Verified)]
    [InlineData("VSS/VAL gx39 SR3M.130 30-round magazine", MatchKind.Verified)]
    [InlineData("VSS/VAL 9x39 SR3M13Ø 3Ø-round magazine", MatchKind.Verified)]
    [InlineData("VSS/VAL gx39 SR3M.13@ 3@-round magazine", MatchKind.Verified)]
    [InlineData("VSS/VAL 9x39 SR3M.130 30-round magazine", MatchKind.Verified)]
    public void Logged_reads_of_the_SR3M_magazine(string read, MatchKind expected)
    {
        var m = M(read);
        Assert.Equal(expected, m.Kind);
        Assert.Equal(Sr3m, m.Items[0].Name);
    }

    [Theory]
    [InlineData("VSS/VAL 9x39 SR3M.13@ 3@-round magazine")]
    [InlineData("@@ round")] // no digits: untouched, never throws
    public void At_sign_as_slashed_zero(string read)
    {
        var m = M(read);
        if (read.StartsWith("VSS")) Assert.Equal(MatchKind.Verified, m.Kind);
    }

    [Theory]
    [InlineData("12ga")]
    [InlineData("MP-133 12ga pump-action shotgun")]
    public void Gauge_g_is_not_turned_into_9(string read)
    {
        var m = M(read);
        if (m.Single is { } s) Assert.DoesNotContain("19ga", s.Name);
        Assert.DoesNotContain(m.Items, i => i.Name.Contains("19ga"));
    }

    // Safety: numeric variants must never be verified as a different capacity / caliber.
    [Theory]
    [InlineData("VSS/VAL 9x39 6L24 10-round magazine")]
    [InlineData("VSS/VAL 9x39 6L25 20-round magazine (Plum)")]
    [InlineData("VSS/VAL 9x39 30-round magazine")]
    [InlineData("AK-74 5.45x39 6L23 30-round magazine")]
    [InlineData("AK-74 5.45x39 6L31 60-round magazine")]
    public void Exact_numeric_variants_stay_themselves(string name)
    {
        var m = M(name);
        // Never verified as a different item (a name shared by several catalog entries may be a Conflict listing them).
        Assert.NotEqual(MatchKind.PossibleWeak, m.Kind);
        Assert.Contains(m.Items, i => i.Name == name);
        Assert.All(m.Items, i => Assert.Equal(name, i.Name));
    }

    [Theory]
    [InlineData("VSS/VAL gx39 SR3M.130 10-round magazine")]
    [InlineData("VSS/VAL gx39 SR3M.130 20-round magazine")]
    [InlineData("VSS/VAL 9x39 SR3M.13@ 1@-round magazine")]
    [InlineData("VSS/VAL 9x39 SR3M.13@ 2@-round magazine")]
    [InlineData("VSS/VAL gx39 6L24 30-round magazine")]
    public void Wrong_capacity_is_never_verified_as_the_30_round_SR3M(string read)
    {
        var m = M(read);
        Assert.False(m.Kind == MatchKind.Verified && m.Single?.Name == Sr3m, $"{read} -> {m.Kind} {m.Single?.Name}");
    }

    [Theory]
    [InlineData("VSS/VAL gx18 SR3M.130 30-round magazine")]
    [InlineData("VSS/VAL gx19 SR3M.130 30-round magazine")]
    public void Other_g_calibers_are_not_verified_as_9x39(string read)
    {
        var m = M(read);
        Assert.False(m.Kind == MatchKind.Verified && m.Single?.Name == Sr3m, $"{read} -> {m.Kind} {m.Single?.Name}");
    }

    [Fact]
    public void Multi_read_consensus_verifies_when_the_good_reads_are_repaired()
    {
        // Same reads as the log: 2× read also lost an S (suggestion only); 1.5×, Tesseract and 4× become exact.
        var attempts = new[]
        {
            ("VS/VAL gx39 SR3M13Ø 3Ø-round / magazine", 2.0),
            ("VSS/VAL gx39 SR3M13Ø 3Ø-round / magazine", 1.5),
            ("VSS/VAL 9x39 SR3M.13@ 3@-round / magazine", 3.0),
            ("VSS/VAL gx39 SR3M13Ø 3Ø-round / magazine", 4.0),
        }.Select(a => new ReadAttempt(new OcrRead("ocr", a.Item2, a.Item1.Split(" / "), 0, 0, TimeSpan.Zero, null), M(a.Item1))).ToList();
        Assert.Equal(MatchKind.PossibleStrong, attempts[0].Match.Kind);
        Assert.All(attempts.Skip(1), a => Assert.Equal(MatchKind.Verified, a.Match.Kind));
        var agg = HoverRecognizer.Aggregate(attempts);
        Assert.NotNull(agg);
        Assert.Equal(MatchKind.Verified, agg!.Kind);
        Assert.Equal(Sr3m, agg.Single!.Name);
    }

    [Fact]
    public async Task Icon_image_agreement_does_not_upgrade_a_weak_suggestion_by_itself()
    {
        // Documented behaviour: the icon check only picks among candidates; it never turns a weak text read into Verified.
        var weak = M("VS/VAL gx39 SR3M13Ø 3Ø-round / magazine");
        Assert.Equal(MatchKind.PossibleStrong, weak.Kind); // after the repair this read is one letter off
        var forcedWeak = weak with { Kind = MatchKind.PossibleWeak };
        var after = await IconVisualTiebreaker.ApplyAsync(forcedWeak, null, null, enabled: true);
        Assert.NotEqual(MatchKind.Verified, after.Kind);
    }
}
