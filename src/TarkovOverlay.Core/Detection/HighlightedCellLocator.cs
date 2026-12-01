namespace TarkovOverlay.Core.Detection;

/// <summary>
/// The inventory / loot / flea cell (or multi-cell footprint) currently highlighted under the cursor,
/// with a crop of the item artwork.
/// </summary>
public sealed record HighlightedCell(PixelRect Bounds, int Pitch, int CellsWide, int CellsTall, RgbImage Icon)
{
    public int Slots => Math.Max(1, CellsWide) * Math.Max(1, CellsTall);
}

/// <summary>
/// 1.6.1: locates the highlighted stash/loot/flea cell under the pointer. Tarkov paints a slightly
/// lighter fill on the hovered item's grid footprint and a crisp grid border, so a 1×1 bullet can be
/// told apart from a 4×2 rifle sitting in the cell above it.
/// </summary>
public static class HighlightedCellLocator
{
    public static HighlightedCell? Locate(RgbImage img, int cursorX, int cursorY, PixelRect? tooltip, int screenHeight)
    {
        int nominal = StackCountLocator.NominalPitch(screenHeight);
        var loc = StackCountLocator.Locate(img, cursorX, cursorY, tooltip, nominal);
        if (loc.Cell is not { } seed || loc.Pitch <= 0) return null;
        int p = loc.Pitch;
        var origin = CellOrigin(seed, p);
        // Neighbourhood of cells around the pointer (enough for a 6×2 weapon, not the whole stash).
        int col0 = (int)Math.Floor((double)(cursorX - origin.x) / p);
        int row0 = (int)Math.Floor((double)(cursorY - origin.y) / p);
        int cMin = col0 - 6, cMax = col0 + 6, rMin = row0 - 4, rMax = row0 + 4;

        double SeedLuma(int col, int row) => CellFillLuma(img, origin.x + col * p, origin.y + row * p, p, tooltip);
        double seedLuma = SeedLuma(col0, row0);
        if (double.IsNaN(seedLuma)) return Crop(img, seed, p, 1, 1);

        // Empty stash cells are a darker flat grey than a highlighted item. Compare the cursor cell
        // to a ring of neighbours; if it is clearly brighter, flood cells of similar fill.
        var ring = new List<double>();
        for (int r = rMin; r <= rMax; r++)
            for (int c = cMin; c <= cMax; c++)
            {
                if (Math.Abs(c - col0) + Math.Abs(r - row0) is < 2 or > 6) continue;
                double L = SeedLuma(c, r);
                if (!double.IsNaN(L)) ring.Add(L);
            }
        ring.Sort();
        double baseline = ring.Count == 0 ? seedLuma : ring[ring.Count / 2];
        bool highlighted = seedLuma >= baseline + 6;

        int minC = col0, maxC = col0, minR = row0, maxR = row0;
        if (highlighted)
        {
            var queue = new Queue<(int c, int r)>();
            var seen = new HashSet<(int, int)> { (col0, row0) };
            queue.Enqueue((col0, row0));
            while (queue.Count > 0)
            {
                var (c, r) = queue.Dequeue();
                minC = Math.Min(minC, c); maxC = Math.Max(maxC, c);
                minR = Math.Min(minR, r); maxR = Math.Max(maxR, r);
                foreach (var (dc, dr) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int nc = c + dc, nr = r + dr;
                    if (nc < cMin || nc > cMax || nr < rMin || nr > rMax) continue;
                    if (!seen.Add((nc, nr))) continue;
                    double L = SeedLuma(nc, nr);
                    if (double.IsNaN(L)) continue;
                    // Same highlight wash (tight) — do not walk into a darker neighbouring item.
                    if (Math.Abs(L - seedLuma) <= 7 && L >= baseline + 4)
                        queue.Enqueue((nc, nr));
                }
            }
        }

        int cellsW = maxC - minC + 1, cellsH = maxR - minR + 1;
        var bounds = new PixelRect(origin.x + minC * p, origin.y + minR * p, cellsW * p, cellsH * p)
            .Intersect(new PixelRect(0, 0, img.Width, img.Height));
        if (bounds.IsEmpty) return null;
        return Crop(img, bounds, p, cellsW, cellsH);
    }

    private static (int x, int y) CellOrigin(PixelRect seed, int pitch)
        => (seed.X, seed.Y);

    /// <summary>Mean luma of the cell fill, ignoring bright short-name / stack lettering and the tooltip.</summary>
    public static double CellFillLuma(RgbImage img, int x, int y, int pitch, PixelRect? tooltip)
    {
        int inset = Math.Max(2, pitch / 16);
        int x0 = x + inset, y0 = y + inset, x1 = x + pitch - inset, y1 = y + pitch - inset;
        if (x1 <= x0 || y1 <= y0) return double.NaN;
        long sum = 0; int n = 0;
        for (int py = y0; py < y1; py++)
        {
            if (py < 0 || py >= img.Height) continue;
            for (int px = x0; px < x1; px++)
            {
                if (px < 0 || px >= img.Width) continue;
                if (tooltip is { } t && t.Contains(px, py)) continue;
                var (r, g, b) = img.Get(px, py);
                int mn = Math.Min(r, Math.Min(g, b)), mx = Math.Max(r, Math.Max(g, b));
                if (mn >= 165 && mx - mn <= 50) continue; // short-name / stack lettering
                sum += (r * 2 + g * 3 + b) / 6;
                n++;
            }
        }
        return n < 8 ? double.NaN : sum / (double)n;
    }

    private static HighlightedCell Crop(RgbImage img, PixelRect bounds, int pitch, int cw, int ch)
    {
        int inset = Math.Max(1, pitch / 32);
        var iconRect = new PixelRect(bounds.X + inset, bounds.Y + inset, Math.Max(1, bounds.Width - 2 * inset), Math.Max(1, bounds.Height - 2 * inset))
            .Intersect(new PixelRect(0, 0, img.Width, img.Height));
        var icon = iconRect.IsEmpty ? new RgbImage(1, 1) : img.Crop(iconRect);
        return new HighlightedCell(bounds, pitch, Math.Max(1, cw), Math.Max(1, ch), icon);
    }
}
