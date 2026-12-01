using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Text;

namespace TarkovOverlay.Core.Matching;

/// <summary>
/// 1.3.1: uses the short name painted on the item icon to resolve a "Possible match" / "Several"
/// tooltip result (or a failed tooltip read) without asking the user to pick. A verified full-name
/// match is never changed. If the icon text doesn't agree with the tooltip candidates, the tooltip
/// result is kept (a bad icon read must not override a better name).
/// </summary>
public static class IconShortNameTiebreaker
{
    public const string Repair = "icon short name";

    public static MatchResult Apply(ItemIndex index, MatchResult tooltip, IEnumerable<string>? iconTexts) =>
        Apply(index, tooltip, iconTexts, out _);

    /// <summary>1.6.2: as <see cref="Apply(ItemIndex, MatchResult, IEnumerable{string}?)"/>, plus a short explanation of every icon text that was rejected (for overlay.log).</summary>
    public static MatchResult Apply(ItemIndex index, MatchResult tooltip, IEnumerable<string>? iconTexts, out string notes)
    {
        var log = new List<string>();
        notes = "";
        if (tooltip.Kind == MatchKind.Verified) return tooltip;
        if (iconTexts == null) return tooltip;
        MatchResult best = tooltip;
        foreach (var raw in iconTexts)
        {
            var next = Decide(index, tooltip, raw, out var why);
            if (why != null) log.Add(why);
            if (Better(next, best)) best = next;
            if (best.Kind == MatchKind.Verified) break;
        }
        notes = string.Join("; ", log);
        return best;
    }

    public static MatchResult ApplyOne(ItemIndex index, MatchResult tooltip, string? iconText) => Decide(index, tooltip, iconText, out _);

    private static MatchResult Decide(ItemIndex index, MatchResult tooltip, string? iconText, out string? why)
    {
        why = null;
        if (tooltip.Kind == MatchKind.Verified) return tooltip;
        var hits = Hits(index, iconText);
        if (hits.Count == 0) return tooltip;

        var pool = Pool(tooltip);
        if (pool != null)
        {
            hits = hits.Where(h => pool.Contains(h.Id)).ToList();
            if (hits.Count == 0) { why = $"icon '{iconText}' not among the tooltip candidates"; return tooltip; } // icon disagrees with the tooltip — keep the tooltip
        }
        else if (!AgreesWithTooltipText(tooltip.Text, hits))
        {
            // 1.6.2: the tooltip gave readable text that matches no item and has no candidates. A short name read off the
            // icon art may only fill that gap if it is plausibly the same item; an unrelated short name ("Green" for an
            // "Obdolbos cocktail injector" tooltip) is OCR noise and must never become a card.
            why = $"icon '{iconText}' → {hits.Count} item(s) unrelated to tooltip text '{Shorten(tooltip.Text)}' (ignored)";
            return tooltip;
        }

        string repair = string.IsNullOrEmpty(tooltip.Repair) ? Repair : tooltip.Repair + "; " + Repair;
        if (hits.Count == 1)
            return new MatchResult(MatchKind.Verified, hits, tooltip.Text.Length > 0 ? tooltip.Text : hits[0].Name, repair, tooltip.Stage);
        // Narrowed, but still shared (e.g. loose ammo and its packs all say "M995").
        if (pool != null && hits.Count >= tooltip.Items.Count && tooltip.Kind != MatchKind.None)
            return tooltip;
        return new MatchResult(MatchKind.Several, hits.Take(12).ToList(), tooltip.Text, repair, tooltip.Stage);
    }

    private static string Shorten(string t) => t.Length > 40 ? t[..40] + "…" : t;

    /// <summary>
    /// 1.6.2: true when there is nothing legible in the tooltip text to contradict the icon hits (fewer than 6 letters),
    /// or when any word of the tooltip text is within a couple of edits of a word in a hit's full name, or the whole
    /// strings are broadly similar (an OCR-garbled name still shares letters with the real one).
    /// </summary>
    public static bool AgreesWithTooltipText(string? tooltipText, IReadOnlyList<CatalogItem> hits)
    {
        var q = NameNormalizer.Compact(tooltipText ?? "");
        int letters = q.Count(char.IsLetter);
        if (letters < 6) return true;
        var qTokens = Tokens(tooltipText!, 4);
        foreach (var h in hits)
        {
            foreach (var name in new[] { h.Name, h.ShortName ?? "" })
            {
                if (name.Length == 0) continue;
                var c = NameNormalizer.Compact(name);
                if (c.Length > 0)
                {
                    int max = Math.Max(q.Length, c.Length);
                    if (1.0 - (double)Levenshtein.Distance(q, c, max) / max >= 0.5) return true;
                }
                foreach (var nt in Tokens(name, 3))
                    foreach (var qt in qTokens)
                    {
                        int allowed = Math.Min(nt.Length, qt.Length) >= 7 ? 2 : 1;
                        if (Math.Abs(nt.Length - qt.Length) <= allowed && Levenshtein.Distance(qt, nt, allowed) <= allowed) return true;
                    }
            }
        }
        return false;
    }

    private static List<string> Tokens(string text, int minLen) =>
        System.Text.RegularExpressions.Regex.Split(text.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+").Where(t => t.Length >= minLen).ToList();

    /// <summary>Catalog items whose short name matches the icon text (exact compact, or a unique 1-glyph fold).</summary>
    public static IReadOnlyList<CatalogItem> Hits(ItemIndex index, string? iconText)
    {
        var seen = new Dictionary<string, CatalogItem>(StringComparer.Ordinal);
        foreach (var variant in Variants(iconText))
        {
            foreach (var it in index.ExactShort(variant))
                seen.TryAdd(it.Id, it);
        }
        if (seen.Count > 0) return seen.Values.ToList();
        // One-character OCR slip, only when it points at a single short name.
        var close = NameNormalizer.Compact(iconText ?? "").Length >= 4 ? index.CloseShort(iconText, maxDistance: 1) : Array.Empty<CatalogItem>();
        return close.Count == 1 ? close : Array.Empty<CatalogItem>();
    }

    private static HashSet<string>? Pool(MatchResult tooltip)
    {
        if (tooltip.Items.Count == 0 && tooltip.Alternatives.Count == 0) return null;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var it in tooltip.Items) ids.Add(it.Id);
        foreach (var it in tooltip.Alternatives) ids.Add(it.Id);
        return ids;
    }

    /// <summary>The raw label, plus a copy without a trailing stack-count if the remainder still looks like a name.</summary>
    public static IEnumerable<string> Variants(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        yield return text;
        var c = NameNormalizer.Compact(text);
        int i = c.Length;
        while (i > 0 && char.IsDigit(c[i - 1])) i--;
        if (i >= 3 && i < c.Length) yield return c[..i];
    }

    private static bool Better(MatchResult a, MatchResult b)
    {
        int Sa(MatchResult m) => m.Kind == MatchKind.Verified ? 3 : m.Kind == MatchKind.Several && m.Repair?.Contains(Repair) == true ? 2 : m.Kind != b.Kind && m.Items.Count > 0 && m.Items.Count < Math.Max(2, b.Items.Count) ? 2 : 0;
        if (Sa(a) != Sa(b)) return Sa(a) > Sa(b);
        if (a.Kind == MatchKind.Several && b.Kind == MatchKind.Several) return a.Items.Count < b.Items.Count;
        return false;
    }
}
