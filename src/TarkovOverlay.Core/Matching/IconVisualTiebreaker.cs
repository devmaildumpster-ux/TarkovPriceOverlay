using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Detection;

namespace TarkovOverlay.Core.Matching;

/// <summary>
/// 1.6.1: uses the highlighted cell's grid size (and, when icons are available, a colour/structure
/// comparison) to break "Several possible matches" / "Possible match" ties and to reject a wildly
/// wrong shape (a 1×1 bullet vs a rifle). A verified unique exact full-name OCR match is never overridden.
/// </summary>
public static class IconVisualTiebreaker
{
    /// <summary>Combined score at or above this can pick a winner or drop a clearly wrong pool.</summary>
    public const double MinKeep = 0.40;
    public const double MinWinner = 0.55;
    public const double WinnerMargin = 0.12;

    public static Task<MatchResult> ApplyAsync(
        MatchResult current,
        HighlightedCell? cell,
        IItemIconSource? icons,
        bool enabled,
        CancellationToken ct = default)
        => ApplyAsync(current, cell, icons, enabled, cellIcon: null, ct);

    /// <param name="cellIcon">Optional pre-cropped cell art (defaults to <see cref="HighlightedCell.Icon"/>).</param>
    public static async Task<MatchResult> ApplyAsync(
        MatchResult current,
        HighlightedCell? cell,
        IItemIconSource? icons,
        bool enabled,
        RgbImage? cellIcon,
        CancellationToken ct = default)
    {
        if (!enabled || current.Kind == MatchKind.Verified) return current;
        if (cell == null && icons == null) return current;
        var pool = current.Items;
        if (pool.Count == 0) return current;

        var scored = new List<(CatalogItem Item, double Shape, double Visual, double Combined, bool HasVisual)>();
        var probe = cellIcon ?? cell?.Icon;
        IconVisualComparer.Features? probeFeat = probe != null ? IconVisualComparer.Extract(probe) : null;

        foreach (var item in pool)
        {
            ct.ThrowIfCancellationRequested();
            double shape = ShapeScore(item, cell);
            double visual = 0;
            bool hasVisual = false;
            if (probeFeat != null && icons != null)
            {
                try
                {
                    var icon = await icons.GetAsync(item, ct).ConfigureAwait(false);
                    if (icon != null)
                    {
                        visual = IconVisualComparer.Score(probeFeat, IconVisualComparer.Extract(icon));
                        hasVisual = true;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
                { /* offline: fall back to shape only */ }
            }
            double combined = hasVisual ? 0.35 * shape + 0.65 * visual : shape;
            scored.Add((item, shape, visual, combined, hasVisual));
        }

        scored.Sort((a, b) => b.Combined.CompareTo(a.Combined));
        if (scored.Count == 0) return current;

        var note = Note(cell, scored);

        // When we actually compared pictures, a size-only match is not enough — a 1×1 gas block
        // must not beat a 1×1 brass bullet just because tarkov.dev also lists it as 1×1.
        const double minVisual = 0.55;
        bool anyVisual = scored.Any(s => s.HasVisual);
        if (anyVisual)
            scored = scored.Where(s => s.HasVisual && s.Visual >= minVisual).ToList();

        if (scored.Count == 0)
            return MatchResult.NoMatch(current.Text) with { Repair = Join(current.Repair, note + " rejected as a poor visual / size fit") };

        var best = scored[0];
        if (best.Combined < MinKeep)
            return MatchResult.NoMatch(current.Text) with { Repair = Join(current.Repair, note + " rejected as a poor visual / size fit") };

        var keep = scored.Where(s => s.Combined >= MinKeep && best.Combined - s.Combined <= WinnerMargin).Select(s => s.Item).ToList();
        bool clearWinner = scored.Count == 1
            || (best.Combined >= MinWinner && (scored.Count < 2 || best.Combined - scored[1].Combined >= WinnerMargin));

        if (clearWinner)
        {
            var kind = current.Kind == MatchKind.PossibleWeak ? MatchKind.PossibleWeak : MatchKind.PossibleStrong;
            return new MatchResult(kind, new[] { best.Item }, current.Text, Join(current.Repair, note), current.Stage)
            {
                Alternatives = scored.Skip(1).Select(s => s.Item).ToList(),
            };
        }

        if (keep.Count == pool.Count && keep.Select(i => i.Id).SequenceEqual(pool.Select(i => i.Id)))
            return current;
        return new MatchResult(keep.Count == 1 ? MatchKind.PossibleStrong : MatchKind.Several, keep, current.Text, Join(current.Repair, note), current.Stage);
    }

    /// <summary>
    /// 1.0 when the catalog size matches the highlighted footprint, down to 0 when it cannot be that item.
    /// The tarkov.dev base rifle sometimes reports 1×1 (the real stash size lives on the preset), so a
    /// <c>gun</c> / <c>preset</c> sitting in a 1×1 cell is also treated as a mismatch.
    /// </summary>
    public static double ShapeScore(CatalogItem item, HighlightedCell? cell)
    {
        if (cell == null) return 1;
        int cw = Math.Max(1, cell.CellsWide), ch = Math.Max(1, cell.CellsTall);
        int iw = Math.Max(1, item.Width ?? 0), ih = Math.Max(1, item.Height ?? 0);
        if (item.Width is null || item.Height is null)
        {
            // Unknown catalog size: only apply the type heuristic.
            return TypePenalty(item, cw, ch);
        }

        // Treat rotated footprints (2×1 vs 1×2) as the same shape.
        var (cwS, chS) = cw >= ch ? (cw, ch) : (ch, cw);
        var (iwS, ihS) = iw >= ih ? (iw, ih) : (ih, iw);
        double score;
        if (cw == iw && ch == ih) score = 1;
        else if (cwS == iwS && chS == ihS) score = 0.92;
        else if (Math.Abs(cw - iw) + Math.Abs(ch - ih) == 1) score = 0.35;
        else if (Math.Abs(cwS - iwS) + Math.Abs(chS - ihS) == 1) score = 0.28;
        else score = 0.05;

        return Math.Min(score, TypePenalty(item, cw, ch));
    }

    private static double TypePenalty(CatalogItem item, int cw, int ch)
    {
        var types = item.Types ?? Array.Empty<string>();
        bool isGun = types.Any(t => t.Equals("gun", StringComparison.OrdinalIgnoreCase)
                                 || t.Equals("preset", StringComparison.OrdinalIgnoreCase));
        bool isAmmo = types.Any(t => t.Equals("ammo", StringComparison.OrdinalIgnoreCase));
        if (cw == 1 && ch == 1 && isGun) return 0.05;
        if ((cw * ch) >= 4 && isAmmo) return 0.05;
        return 1;
    }

    private static string Note(HighlightedCell? cell, List<(CatalogItem Item, double Shape, double Visual, double Combined, bool HasVisual)> scored)
    {
        var size = cell == null ? "no cell" : $"{cell.CellsWide}×{cell.CellsTall} cell";
        var top = string.Join(", ", scored.Take(3).Select(s => $"{s.Item.ShortName ?? s.Item.Name}:{s.Combined:0.00}"));
        return $"icon image ({size}): {top}";
    }

    private static string? Join(string? existing, string add)
        => string.IsNullOrEmpty(existing) ? add : existing + "; " + add;
}
