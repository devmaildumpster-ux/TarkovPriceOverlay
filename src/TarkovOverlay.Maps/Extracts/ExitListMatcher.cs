using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TarkovOverlay.Maps.Extracts;

/// <summary>
/// Matches the extract names Tarkov lists after pressing O (read with OCR) to the map's extracts.
/// Pure string logic; the capture/OCR side lives in the app.
/// </summary>
public static class ExitListMatcher
{
    public sealed record Match(string ExtractId, string ExtractName, string Line, double Score);

    public static List<Match> MatchLines(IEnumerable<string> ocrLines, IEnumerable<(string Id, string Name)> extracts, double minScore = 0.8)
    {
        var ex = extracts.Select(e => (e.Id, e.Name, Key: Normalize(e.Name))).Where(e => e.Key.Length > 0).ToList();
        var res = new List<Match>();
        foreach (var raw in ocrLines)
        {
            var line = Normalize(StripDecorations(raw, out bool isTransitRow));
            if (line.Length < 3) continue;
            if (!isTransitRow && (line.StartsWith("transit to ", StringComparison.Ordinal) || line.StartsWith("iransit to ", StringComparison.Ordinal)))
                isTransitRow = true;
            var pool = isTransitRow ? ex.Where(e => e.Key.Contains("transit", StringComparison.Ordinal)).ToList() : ex;
            if (pool.Count == 0) continue;
            double bestScore = 0;
            foreach (var e in pool) bestScore = Math.Max(bestScore, Score(line, e.Key));
            if (bestScore < minScore) continue;
            // 1.2.7: every extract with the best score counts (the feed can list the same exit twice, e.g. a PMC and a
            // Scav "Railway Exfil" on Interchange; whichever copy the map draws must be marked as listed).
            foreach (var e in pool)
                if (Score(line, e.Key) >= bestScore - 1e-9 && !res.Any(r => r.ExtractId == e.Id))
                    res.Add(new Match(e.Id, e.Name, raw, bestScore));
        }
        return res;
    }

    /// <summary>
    /// 1.4.1: PMC raids label rows EXFIL01…; Scav raids use EXIT01…. Used to set Auto (from the raid)
    /// even in PvE, where the log countdown heuristic is not trusted. Standalone words ("Exit to Woods",
    /// "Railway Exfil") are ignored; only numbered row labels count.
    /// </summary>
    public static PlayerSide? InferPlayerSide(IEnumerable<string> ocrLines)
    {
        bool exit = false, exfil = false;
        foreach (var raw in ocrLines)
        {
            var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                var pm = RowLabelPrefix.Match(parts[i]);
                if (!pm.Success) continue;
                var after = parts[i][pm.Length..];
                bool numbered = after.Length == 0
                    ? i + 1 < parts.Length && RowNumberStandalone.IsMatch(parts[i + 1])
                    : RowNumberStandalone.IsMatch(after) || (after.Length >= 3 && RowNumberGlued.IsMatch(after));
                if (!numbered) continue;
                if (pm.Groups["exit"].Success) exit = true;
                else if (pm.Groups["exfil"].Success) exfil = true;
            }
        }
        if (exit && !exfil) return PlayerSide.Scav;
        if (exfil && !exit) return PlayerSide.Pmc;
        return null;
    }

    // Row labels: "EXFIL01" (PMC), "EXIT01" (Scav), "TRANSIT02", and OCR variants (case-insensitive, leading
    // punctuation like "“EXFILO2" / "EXITO1", confusions like EXF1L, EX1T01, EXI701, EXFIL@1, EXFILOL, space-separated
    // "EXFIL 01" / "EXIT 01", or glued to the name like "EXFIL01Scav" / "EXIT01Gate").
    // 1.2.7+: only the label is removed. Standalone "Exfil", "Railway Exfil", "Saferoom Exfil", "Exit to Woods",
    // "Expo Checkpoint", and "Transit to ..." (no row number) are kept intact.
    private static readonly Regex RowLabelPrefix = new(
        @"^[^\p{L}\p{N}]*(?:(?<exfil>ex[frp][i1l|!u]{1,2}[l1|!i]?)|(?<exit>ex[i1l|!t7]{1,2}[t7])|(?<transit>[ti1|]?ran[s5][i1l|!h]{1,2}[t7ni1l|!]?))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Green HUD header sitting directly above EXIT01 / EXFIL01 (often glued onto the first row by OCR).
    private static readonly Regex ExtractionHeader = new(
        @"^[^\p{L}\p{N}]*(?:f[il1|!]n[d]|fnd)\s+an\s+extract(?:[il1|!]on)?\s+po[il1|!]nt\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex RowNumberStandalone = new(
        @"^[0-9OoQDIlL|!@SsGgaqdT\]\?]{1,3}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex RowNumberGlued = new(
        @"^[0-9OoQDIl|!@sd]{2}",
        RegexOptions.CultureInvariant);

    private static readonly Regex TimerToken = new(
        @"^[\(\[]?[0-9OoQDIl|!@?]{1,2}(?:[:.;][0-9OoQDIl|!@?B]{2}){1,2}[\)\]]?s?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex QuestionJunk = new(
        @"^[0-9A-Za-z|!@?]{2,}\?$|^[\?]{2,}$|^[27P\?]{4,}$",
        RegexOptions.CultureInvariant);

    /// <summary>Removes "EXFIL01" / "EXIT01" / "TRANSIT01", the "Find an extraction point" header, times ("0:00:28", "00:07:30", "0.00.28", "??:??:??"), "?????" noise, and status words around the name.</summary>
    internal static string StripDecorations(string s) => StripDecorations(s, out _);

    internal static string StripDecorations(string s, out bool isTransitRow)
    {
        isTransitRow = false;
        s = ExtractionHeader.Replace(s.Trim(), "", 1);
        var parts = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        while (parts.Count > 1 && !parts[0].Any(char.IsLetterOrDigit)) parts.RemoveAt(0);

        for (int i = 0; i < parts.Count; i++)
        {
            var pm = RowLabelPrefix.Match(parts[i]);
            if (!pm.Success) continue;
            var after = parts[i][pm.Length..];
            bool transitHit = pm.Groups["transit"].Success;
            if (after.Length == 0)
            {
                if (i == 0 && i + 1 < parts.Count && RowNumberStandalone.IsMatch(parts[i + 1]))
                {
                    if (transitHit) isTransitRow = true;
                    parts.RemoveAt(i + 1);
                    parts.RemoveAt(i--);
                }
                continue;
            }
            if (RowNumberStandalone.IsMatch(after))
            {
                if (transitHit) isTransitRow = true;
                parts.RemoveAt(i--);
                continue;
            }
            if (after.Length >= 3 && RowNumberGlued.IsMatch(after))
            {
                if (transitHit) isTransitRow = true;
                parts[i] = after[2..];
            }
        }

        parts.RemoveAll(p => TimerToken.IsMatch(p) || (p.Contains(':') && (p.Count(c => char.IsDigit(c) || c is 'O' or 'o') >= 2 || p.Count(c => c == '?') >= 2)));

        // Split colon/dot timers at the end like "0 : 00 : 28"
        while (parts.Count >= 3 && (parts[^2] == ":" || parts[^2] == ".") && parts[^1].Length <= 2 && parts[^3].Length <= 2 &&
               parts[^1].All(c => char.IsDigit(c) || c is 'O' or 'o' or '?') &&
               parts[^3].All(c => char.IsDigit(c) || c is 'O' or 'o' or '?'))
        {
            parts.RemoveAt(parts.Count - 1);
            parts.RemoveAt(parts.Count - 1);
            if (parts.Count > 0 && parts[^1].Length <= 2 && parts[^1].All(c => char.IsDigit(c) || c is 'O' or 'o' or '?'))
                parts.RemoveAt(parts.Count - 1);
        }

        string[] status = { "pending...", "pending", "open", "closed", "requirement", "requirement...", "not", "available", "unavailable", "check", "requirements", "required" };
        while (parts.Count > 0)
        {
            var last = parts[^1];
            if (status.Contains(last.ToLowerInvariant())) { parts.RemoveAt(parts.Count - 1); continue; }
            if (parts.Count >= 2 && QuestionJunk.IsMatch(last) && !last.Equals("Labyrinth?", StringComparison.OrdinalIgnoreCase))
            {
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            if (parts.Count >= 2 && !last.Any(char.IsLetterOrDigit)) { parts.RemoveAt(parts.Count - 1); continue; }
            break;
        }
        while (parts.Count > 1 && !parts[0].Any(char.IsLetterOrDigit)) parts.RemoveAt(0);
        return string.Join(' ', parts);
    }

    internal static string Normalize(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    /// <summary>1 − normalized Levenshtein distance, also tried against the extract's text without "(…)" parts.</summary>
    internal static double Score(string line, string name)
    {
        double s = ScoreTarget(line, name);
        var shortName = Normalize(Regex.Replace(name, @"\b(co op|flare)\b", "")).Trim();
        if (shortName.Length > 0 && shortName != name) s = Math.Max(s, ScoreTarget(line, shortName));
        return s;
    }

    private static double ScoreTarget(string line, string target)
    {
        if (line == target) return 1;
        double s = Similarity(line, target);
        // 1.2.7: a row cut off at the right edge ("Power Station V-", "Scav Camp (Co-0") still names the exit
        if (line.Length >= 8 && line.Length >= target.Length * 0.6 && line.Length < target.Length)
            s = Math.Max(s, 0.9 * Similarity(line, target[..line.Length]));

        var lineNoSp = line.Replace(" ", "");
        var targetNoSp = target.Replace(" ", "");
        if (lineNoSp.Length >= 6 && targetNoSp.Length >= 6)
            s = Math.Max(s, 0.95 * Similarity(lineNoSp, targetNoSp));

        if (target.Length >= 6)
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 1)
            {
                for (int i = 0; i < words.Length; i++)
                {
                    var sb = new StringBuilder();
                    for (int j = i; j < words.Length; j++)
                    {
                        if (j > i) sb.Append(' ');
                        sb.Append(words[j]);
                        if (i == 0 && j == words.Length - 1) continue;
                        var span = sb.ToString();
                        if (span.Length < target.Length * 0.6 || span.Length > target.Length * 1.45) continue;
                        double spanSim = Similarity(span, target);
                        var spanNoSp = span.Replace(" ", "");
                        if (spanNoSp.Length >= 6 && targetNoSp.Length >= 6)
                            spanSim = Math.Max(spanSim, 0.95 * Similarity(spanNoSp, targetNoSp));
                        // Exact span is the extract name: full credit only when the leftover words are decorations
                        // (EXIT01, a timer, "Find an extraction point"), not other name words ("Path to Lighthouse"
                        // must not also mark "Lighthouse").
                        if (spanSim >= 0.97 && words.Where((_, k) => k < i || k > j).All(IsDecorationToken))
                        { if (spanSim > s) s = spanSim; continue; }
                        double weighted = spanSim * (0.72 + 0.26 * Math.Min(1.0, (double)span.Length / line.Length));
                        if (weighted > s) s = weighted;
                    }
                }
            }
        }
        return s;
    }

    private static readonly HashSet<string> HeaderWords = new(StringComparer.Ordinal)
        { "find", "fnd", "stay", "in", "the", "an", "extraction", "extract", "extractlon", "point", "po1nt" };

    /// <summary>Tokens that can sit next to a name without being part of it (row labels, timers, HUD header).</summary>
    private static bool IsDecorationToken(string word) =>
        word.Length <= 2 || word.Any(char.IsDigit) || HeaderWords.Contains(word);

    internal static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        var d = Levenshtein(a, b);
        return 1.0 - (double)d / Math.Max(a.Length, b.Length);
    }

    /// <summary>
    /// Pairwise OCR look-alikes in thin grey HUD type (ZB-014 read as 70-014 / 28-014).
    /// Pairs are not transitive: 0 may look like B, and 8 may look like B, but 0 and 8 stay distinct
    /// so "Gate 0" does not match "Gate 8".
    /// </summary>
    internal static bool SameGlyph(char a, char b)
    {
        if (a == b) return true;
        a = char.ToLowerInvariant(a);
        b = char.ToLowerInvariant(b);
        if (a > b) (a, b) = (b, a);
        return (a, b) is
            ('2', 'z') or ('7', 'z') or
            ('0', 'b') or ('8', 'b') or
            ('0', 'o') or
            ('1', 'i') or ('1', 'l') or
            ('5', 's') or
            ('6', 'g');
    }

    private static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (SameGlyph(a[i - 1], b[j - 1]) ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
