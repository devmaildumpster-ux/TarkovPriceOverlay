namespace TarkovOverlay.Core.Detection;

/// <summary>
/// 1.6.1: finds a tight grey-framed Tarkov name tooltip even when the dark connected-component
/// pass leaked through a gappy anti-aliased border into neighbouring stash art (which drops
/// coverage below <see cref="DetectionParams.MinCoverage"/> and would otherwise reject the real
/// tooltip, leaving a stash-cell label or the icon short-name reader to guess).
/// </summary>
public static class TooltipFrameFinder
{
    /// <summary>Accepted framed interiors near the cursor, scored the same way as the component pass.</summary>
    public static List<TooltipCandidate> Find(RgbImage img, int cursorX, int cursorY, DetectionParams p)
    {
        // Only look around the pointer — stash grids are full of grey rectangles.
        int padX = 280, padY = 160;
        int xMin = Math.Max(0, cursorX - padX), xMax = Math.Min(img.Width - 1, cursorX + padX);
        int yMin = Math.Max(0, cursorY - padY), yMax = Math.Min(img.Height - 1, cursorY + padY);
        int w = img.Width, h = img.Height, bw = xMax - xMin + 1, bh = yMax - yMin + 1;
        var grey = new bool[bh * bw];
        for (int gy = yMin; gy <= yMax; gy++)
            for (int gx = xMin; gx <= xMax; gx++)
            {
                var (R, G, B) = img.Get(gx, gy);
                int mn = Math.Min(R, Math.Min(G, B)), mx = Math.Max(R, Math.Max(G, B));
                grey[(gy - yMin) * bw + (gx - xMin)] = mx >= p.BorderGrayMin && mx <= p.BorderGrayMax && mx - mn <= p.BorderMaxSpread;
            }

        var inner = new PixelRect(0, 0, w, h);
        var found = new List<TooltipCandidate>();
        var seen = new HashSet<(int, int, int, int)>();

        int y = yMin;
        while (y <= yMax)
        {
            int x = xMin;
            bool anyRun = false;
            while (x <= xMax)
            {
                int lx = x - xMin, ly = y - yMin;
                while (x <= xMax && !grey[ly * bw + (x - xMin)]) x++;
                int x0 = x;
                while (x <= xMax && grey[ly * bw + (x - xMin)]) x++;
                int run = x - x0;
                if (run < p.MinWidth) continue;
                if (run > Math.Min(400, bw * 3 / 4)) continue;
                anyRun = true;
                TryRun(img, grey, xMin, yMin, bw, x0, x - 1, y, cursorX, cursorY, inner, p, found, seen);
                // A compact, high-scoring name box next to the pointer is what we want; stop early.
                if (found.Any(c => c.Score >= 1200 && c.Interior.Height <= 52))
                    return found;
            }
            y += anyRun ? 2 : 1;
        }
        return found;
    }

    private static void TryRun(RgbImage img, bool[] grey, int xMin, int yMin, int bw,
        int x0, int x1, int top, int cx, int cy,
        PixelRect inner, DetectionParams p, List<TooltipCandidate> found, HashSet<(int, int, int, int)> seen)
    {
        int maxH = Math.Min(p.MaxHeight + 4, img.Height - top - 1);
        if (maxH < p.MinHeight) return;
        int searchH = Math.Min(maxH, 56); // typical 1–2 line name box; taller only if clearly wide

        for (int inset = 0; inset <= 2; inset++)
        {
            int L = x0 + inset, R = x1 - inset;
            if (R - L + 1 < p.MinWidth) break;
            if (RowGray(grey, xMin, yMin, bw, L, R, top) < 0.75) continue;

            int yMax = top + searchH - 1;
            // Allow a taller, clearly wide box (two-line names, not a 64×64 stash cell).
            int wideMax = top + maxH - 1;
            for (int bottom = top + p.MinHeight - 1; bottom <= wideMax; bottom++)
            {
                int boxW = R - L + 1, boxH = bottom - top + 1;
                if (bottom > yMax)
                {
                    double aspect = (double)Math.Min(boxW, boxH) / Math.Max(1, Math.Max(boxW, boxH));
                    if (aspect >= 0.65) continue; // square-ish and taller than a name line: stash cell
                }
                if (RowGray(grey, xMin, yMin, bw, L, R, bottom) < 0.78) continue;
                if (ColGray(grey, xMin, yMin, bw, top, bottom, L) < 0.70) continue;
                if (ColGray(grey, xMin, yMin, bw, top, bottom, R) < 0.70) continue;

                var interior = new PixelRect(L + 1, top + 1, R - L - 1, bottom - top - 1);
                if (interior.Width < Math.Max(12, p.MinWidth - 4) || interior.Height < Math.Max(10, p.MinHeight - 4))
                    continue;
                // Skip nearly-square interiors that look like a grid cell, not a fitted title.
                double ia = (double)Math.Min(interior.Width, interior.Height) / Math.Max(1, Math.Max(interior.Width, interior.Height));
                if (interior.Height >= 50 && ia >= 0.72) continue;
                if (!seen.Add((interior.X, interior.Y, interior.Width, interior.Height))) continue;

                int dark = 0, area = interior.Width * interior.Height;
                int darkMax = p.DarkMax;
                for (int yy = interior.Y; yy < interior.Bottom; yy++)
                    for (int xx = interior.X; xx < interior.Right; xx++)
                    {
                        var (cr, cg, cb) = img.Get(xx, yy);
                        if (cr <= darkMax && cg <= darkMax && cb <= darkMax) dark++;
                    }
                if (area > 0 && (double)dark / area < p.MinCoverage - 0.04) continue;

                var cand = TooltipDetector.EvaluateForFrame(img, interior, dark, inner, cx, cy, p);
                if (cand is { Accepted: true }) found.Add(cand);
            }
        }
    }

    private static double RowGray(bool[] grey, int xMin, int yMin, int bw, int x0, int x1, int y)
    {
        int ly = y - yMin;
        if (ly < 0) return 0;
        int hits = 0, total = 0;
        for (int x = x0; x <= x1; x++)
        {
            int lx = x - xMin;
            if (lx < 0 || lx >= bw) continue;
            int i = ly * bw + lx;
            if (i < 0 || i >= grey.Length) continue;
            total++;
            if (grey[i]) hits++;
        }
        return total == 0 ? 0 : (double)hits / total;
    }

    private static double ColGray(bool[] grey, int xMin, int yMin, int bw, int y0, int y1, int x)
    {
        int lx = x - xMin;
        if (lx < 0 || lx >= bw) return 0;
        int hits = 0, total = 0;
        for (int y = y0; y <= y1; y++)
        {
            int ly = y - yMin;
            if (ly < 0) continue;
            int i = ly * bw + lx;
            if (i < 0 || i >= grey.Length) continue;
            total++;
            if (grey[i]) hits++;
        }
        return total == 0 ? 0 : (double)hits / total;
    }
}
