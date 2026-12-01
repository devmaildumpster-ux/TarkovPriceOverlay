using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Matching;
using TarkovOverlay.Core.Text;
using TarkovOverlay.Tests.Fixtures;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>1.4.1: close names (SP/HP, keys, parts) must verify from a clear tooltip, including common OCR slips.</summary>
public class Release141Tests
{
    private static readonly Lazy<ItemIndex> Pve = new(() => new CatalogContext(LiveCatalog.Pve, () => LiveCatalog.FetchedAt).Items);
    private static readonly Lazy<ItemIndex> Pvp = new(() => LiveCatalog.RegularContext.Items);
    private static ItemIndex Index => Pve.Value;

    private static void Verified(ItemIndex idx, string text, string name, int? maxStage = null)
    {
        var m = idx.Match(text);
        Assert.True(m.Kind == MatchKind.Verified, $"{text} → {m.Kind} {m.Repair} [{string.Join(" | ", m.Items.Select(i => i.Name))}]");
        Assert.Equal(name, m.Single!.Name);
        if (maxStage is { } s) Assert.True(m.Stage <= s, $"{text} stage {m.Stage} > {s} ({m.Repair})");
    }

    [Theory]
    [InlineData("7.62x39mm SP", "7.62x39mm SP")]
    [InlineData("7.62x39mm HP", "7.62x39mm HP")]
    [InlineData("7.62x39mm BP gzh", "7.62x39mm BP gzh")]
    [InlineData("7.62x39mm PS gzh", "7.62x39mm PS gzh")]
    [InlineData("7.62x39mm PP gzh", "7.62x39mm PP gzh")]
    [InlineData("7.62x39mm US gzh", "7.62x39mm US gzh")]
    [InlineData("5.45x39mm SP", "5.45x39mm SP")]
    [InlineData("5.45x39mm HP", "5.45x39mm HP")]
    [InlineData("5.56x45mm M855", "5.56x45mm M855")]
    [InlineData("5.56x45mm M856", "5.56x45mm M856")]
    [InlineData("9x39mm SP-5 gs", "9x39mm SP-5 gs")]
    [InlineData("9x39mm SP-6 gs", "9x39mm SP-6 gs")]
    public void ExactAmmoVariants_VerifyAndStayDistinct(string text, string name)
    {
        Verified(Index, text, name, maxStage: 0);
        Verified(Pvp.Value, text, name, maxStage: 0);
    }

    [Theory]
    [InlineData("7.62 39mm SP")]
    [InlineData("7.6239mm SP")]
    [InlineData("7.62-39mm SP")]
    [InlineData("7.62×39mm SP")]
    [InlineData("7.62х39mm SP")] // Cyrillic ха
    public void MissingOrLookalikeCaliberX_VerifiesSp(string text) => Verified(Index, text, "7.62x39mm SP");

    [Fact]
    public void CyrillicLookalikeLetters_VerifyExactName()
    {
        // Р → P, Ѕ → S, Х → x, АК → AK (Cyrillic letters that look like the Latin tooltip glyphs).
        Verified(Index, "7.62x39mm S\u0420", "7.62x39mm SP");
        Verified(Index, "7.62x39mm \u0405P", "7.62x39mm SP");
        Verified(Index, "7.62\u042539mm SP", "7.62x39mm SP");
        Verified(Index, "\u0410\u041A-74 5.45x39 6L31 60-round magazine", "AK-74 5.45x39 6L31 60-round magazine");
    }

    [Fact]
    public void TruncatedUniqueLetterSuffix_Verifies()
    {
        Verified(Index, "7.62x39mm S", "7.62x39mm SP");
        Verified(Index, "5.45x39mm S", "5.45x39mm SP");
        Verified(Pvp.Value, "7.62x39mm S", "7.62x39mm SP");
    }

    [Theory]
    [InlineData("7.62x39mm P")]   // equally close to SP and HP
    [InlineData("7.62x39mm")]    // suffix missing entirely — many variants
    [InlineData("7.62 39mm P")]
    public void AmbiguousSuffix_StaysAChoice(string text)
    {
        var m = Index.Match(text);
        Assert.False(m.IsCredibleFullName, $"{text} → {m.Kind} {m.Single?.Name}");
        Assert.NotEqual(MatchKind.PossibleStrong, m.Kind);
        if (m.Kind == MatchKind.Several)
        {
            Assert.Contains(m.Items, i => i.Name == "7.62x39mm SP");
            Assert.Contains(m.Items, i => i.Name == "7.62x39mm HP");
        }
    }

    [Fact]
    public void KeysAndWeaponParts_ExactAndDigitTies()
    {
        Verified(Index, "Dorm room 204 key", "Dorm room 204 key", maxStage: 0);
        Verified(Index, "Dorm room 206 key", "Dorm room 206 key", maxStage: 0);
        Verified(Index, "AR-15 Colt A2 pistol grip", "AR-15 Colt A2 pistol grip", maxStage: 0);
        Verified(Index, "AR-15 Colt A1 pistol grip", "AR-15 Colt A1 pistol grip", maxStage: 0);
        Verified(Index, "AR-15 War Sport LVOA-S handguard (Black)", "AR-15 War Sport LVOA-S handguard (Black)", maxStage: 0);
        Verified(Index, "AR-15 War Sport LVOA-C handguard (Black)", "AR-15 War Sport LVOA-C handguard (Black)", maxStage: 0);

        var clipKey = Index.Match("Dorm room 20 key");
        Assert.False(clipKey.IsCredibleFullName);
        Assert.NotEqual(MatchKind.PossibleStrong, clipKey.Kind);
        if (clipKey.Kind == MatchKind.Several)
            Assert.True(clipKey.Items.Count(i => i.Name is "Dorm room 203 key" or "Dorm room 204 key" or "Dorm room 206 key") >= 2);

        var clipGrip = Index.Match("AR-15 Colt A pistol grip");
        Assert.False(clipGrip.IsCredibleFullName);
        Assert.NotEqual(MatchKind.PossibleStrong, clipGrip.Kind);
        if (clipGrip.Kind == MatchKind.Several)
        {
            Assert.Contains(clipGrip.Items, i => i.Name.Contains("A1 pistol grip", StringComparison.Ordinal));
            Assert.Contains(clipGrip.Items, i => i.Name.Contains("A2 pistol grip", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void MagazineMissingCaliberX_Verifies()
    {
        const string name = "AK-74 5.45x39 6L31 60-round magazine";
        Verified(Index, "AK-74 5.45 39 6L31 60-round magazine", name);
        Verified(Index, "AK-74 5.45-39 6L31 60-round magazine", name);
        Verified(Pvp.Value, "AK-74 5.45 39 6L31 60-round magazine", name);
    }

    [Fact]
    public void GarbledOrOneLetterTypo_IsNotVerified()
    {
        Assert.Equal(MatchKind.None, Index.Match("zzqx vvv 0000 qqq").Kind);
        var typo = Index.Match("Molot Arms VPO-209 .366 TKM carbne");
        Assert.Equal(MatchKind.PossibleStrong, typo.Kind);
        Assert.Contains("carbine", typo.Single!.Name, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("SIG Sauer TANGO6T 1-6x24 38mm riflescope")]
    [InlineData("AK-74 5.56x45 6L31 60-round magazine")]
    [InlineData("AK-74 5.45x39 6L31 100-round magazine")]
    [InlineData("9x18mm FMJ M882")]
    public void DifferentDigits_StillNotAutoMatched(string text)
    {
        var m = Index.Match(text);
        Assert.False(m.IsCredibleFullName);
        Assert.NotEqual(MatchKind.PossibleStrong, m.Kind);
    }

    [Fact]
    public void IconTiebreaker_DoesNotOverrideAVerifiedName()
    {
        var verified = Index.Match("7.62x39mm SP");
        Assert.Equal(MatchKind.Verified, verified.Kind);
        var after = IconShortNameTiebreaker.Apply(Index, verified, new[] { "HP" });
        Assert.Equal(MatchKind.Verified, after.Kind);
        Assert.Equal("7.62x39mm SP", after.Single!.Name);
    }

    [Fact]
    public void Normalize_MapsMultiplicationAndCyrillicLookalikes()
    {
        Assert.Equal("7.62x39mm sp", NameNormalizer.Normalize("7.62\u00D739mm SP"));
        Assert.Equal("762x39mmsp", NameNormalizer.Compact("7.62\u044539mm \u0405\u0420"));
        Assert.Equal("ak7454539", NameNormalizer.Compact("AK—74 5.45 39"));
    }
}
