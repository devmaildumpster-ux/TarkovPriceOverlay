namespace TarkovOverlay.Maps.Docs;

/// <summary>Battle Pass document types (TerraGroup documents handed in for Season rewards).</summary>
public enum DocKind { Financial, Project, Blueprints, Medical, User, Pmc, Test, Technical }

/// <summary>
/// One document type: the tarkov.dev item id whose loose-loot spots are the spawn positions, the label shown in the app,
/// the category name the community "Tarkov Documents Map" (tarkovdocsmap.com) uses, and a marker colour (RGB).
/// </summary>
public sealed record DocKindInfo(DocKind Kind, string ItemId, string Name, string ShortLabel, string DocsMapCategory, uint Rgb);

public static class DocumentKinds
{
    /// <summary>Item ids are tarkov.dev's (json.tarkov.dev items feed); verified against the live feed in 1.6.2.</summary>
    public static readonly IReadOnlyList<DocKindInfo> All = new DocKindInfo[]
    {
        new(DocKind.Financial, "6a31807f17005505b70d5827", "Financial documents", "Financial", "Financial Doc", 0x00BCD4),
        new(DocKind.Project, "6a3181f178450ec91c0ea1aa", "Project documentation", "Project", "Project Doc", 0x9C6BFF),
        new(DocKind.Blueprints, "6a31824878450ec91c0ea1ae", "Blueprints and technical documentation", "Blueprints", "Blueprints Doc", 0x4F7BFF),
        new(DocKind.Medical, "6a3182dc6cd8de21cf0a3a7d", "Medical documents", "Medical", "Medical Doc", 0x1CE89A),
        new(DocKind.User, "6a3182b72fd891345e047eef", "User documentation", "User", "User Doc", 0xFF7043),
        new(DocKind.Pmc, "6a317b9692cfdcddcb02a58e", "PMC personnel files", "PMC files", "PMC Files", 0x4CAF50),
        new(DocKind.Test, "6a31828557705071410ca00e", "Test documentation", "Test", "Test Doc", 0xE53935),
        new(DocKind.Technical, "6a31830dde69ceafd805afa0", "Technical documentation", "Technical", "Technical Doc", 0xFCBA03),
    };

    /// <summary>Season 2 (UNTAR Control) document item ids from tarkov.dev.</summary>
    public static readonly IReadOnlyList<DocKindInfo> Season2 = new DocKindInfo[]
    {
        All[0] with { ItemId = "6aede7f3179ad57c2e08dc67" },
        All[1] with { ItemId = "6aede7f52510c33996f99bd6" },
        All[2] with { ItemId = "6aede7f6c40bc141ae6e05f8" },
        All[3] with { ItemId = "6aede7f95a386fe500765966" },
        All[4] with { ItemId = "6aede7f80d6d8715ffecbd7d" },
        All[5] with { ItemId = "6aede7f459cabf487f9259ad" },
        All[6] with { ItemId = "6aede7f7493dd60fdd6aec84" },
        All[7] with { ItemId = "6aede7fa93dc8cb89cdfb5df" },
    };

    private static readonly Dictionary<string, DocKindInfo> ByItem = All.Concat(Season2).ToDictionary(k => k.ItemId, StringComparer.Ordinal);
    private static readonly Dictionary<string, DocKindInfo> ByCategory = All.ToDictionary(k => k.DocsMapCategory, StringComparer.OrdinalIgnoreCase);

    public static DocKindInfo Info(DocKind k) => All[(int)k];
    public static int? SeasonOf(string? itemId) =>
        itemId == null ? null : Season2.Any(k => k.ItemId == itemId) ? 2 : All.Any(k => k.ItemId == itemId) ? 1 : null;
    public static DocKindInfo? ForItem(string? itemId) => itemId != null && ByItem.TryGetValue(itemId, out var k) ? k : null;
    public static DocKindInfo? ForCategory(string? category) => category != null && ByCategory.TryGetValue(category.Trim(), out var k) ? k : null;
}
