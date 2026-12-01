namespace TarkovOverlay.Core.Detection;

/// <summary>
/// Isolates exit-list HUD lettering so OCR does not lose rows. The game draws muted grey text
/// (~140–199, not white) on dark translucent bars; a wide horizontal top-hat hollows those 1-pixel
/// strokes. When the lime "Find an extraction point" header is visible we crop to that panel and
/// threshold; otherwise a tighter top-hat still lifts lettering off sky or trees.
/// </summary>
public static class HudTextIsolator
{
    public const double RegionLeftFrac = 0.62;
    public const double RegionWidthFrac = 0.38;
    /// <summary>Header + 5 extracts + 4 transits is ~526 px at 1080p; 0.45 clipped the last transits.</summary>
    public const double RegionHeightFrac = 0.55;
    public const int PanelTextThreshold = 80;

    public static PixelRect ExitListRegion(PixelRect game) =>
        new(game.X + (int)(game.Width * RegionLeftFrac), game.Y, (int)(game.Width * RegionWidthFrac), (int)(game.Height * RegionHeightFrac));

    public static double ExitListScaleFor(int cropHeight) => cropHeight < 700 ? 2.0 : 1.5;

    /// <summary>Upscaled raw panel (or the full crop if the header is not found) — first OCR pass.</summary>
    public static RgbImage ScaleExitList(RgbImage capture)
    {
        var work = TightExitList(capture);
        return work.Scale(ExitListScaleFor(work.Height));
    }

    /// <summary>High-contrast copy used as the second OCR pass (threshold inside the panel, else top-hat).</summary>
    public static RgbImage PrepareExitList(RgbImage capture)
    {
        var panel = FindExitListPanel(capture);
        var work = panel != null ? capture.Crop(panel.Value) : capture;
        var scaled = work.Scale(ExitListScaleFor(work.Height));
        return panel != null ? ThresholdBrightText(scaled, PanelTextThreshold) : IsolateBrightHudText(scaled);
    }

    public static RgbImage TightExitList(RgbImage capture)
    {
        var panel = FindExitListPanel(capture);
        return panel != null ? capture.Crop(panel.Value) : capture;
    }

    /// <summary>
    /// Locates the lime header bar and returns a rectangle covering the header plus the extract rows
    /// beneath it (labels share the header's left edge; the timer sits on the right).
    /// </summary>
    public static PixelRect? FindExitListPanel(RgbImage src)
    {
        if (src.Width < 80 || src.Height < 40) return null;
        int minRun = Math.Max(60, src.Width / 5);
        int y0 = -1, y1 = -1, x0 = src.Width, x1 = 0;
        int scanBottom = Math.Max(8, src.Height / 3);
        for (int y = 0; y < scanBottom; y++)
        {
            int run = 0, runX0 = 0, best = 0, bestX0 = 0, bestX1 = 0;
            for (int x = 0; x < src.Width; x++)
            {
                var (r, g, b) = src.Get(x, y);
                if (IsLime(r, g, b))
                {
                    if (run == 0) runX0 = x;
                    run++;
                    if (run > best) { best = run; bestX0 = runX0; bestX1 = x; }
                }
                else run = 0;
            }
            if (best >= minRun)
            {
                if (y0 < 0) y0 = y;
                y1 = y;
                if (bestX0 < x0) x0 = bestX0;
                if (bestX1 > x1) x1 = bestX1;
            }
        }
        if (y0 < 0 || y1 < y0) return null;
        int headerH = y1 - y0 + 1;
        if (headerH < 6) return null;
        int left = Math.Max(0, x0 - 4);
        int row = Math.Max(headerH, 24);
        int bottom = Math.Min(src.Height, y0 + headerH + row * 11);
        return new PixelRect(left, y0, src.Width - left, bottom - y0);
    }

    internal static bool IsLime(byte r, byte g, byte b) =>
        g >= 140 && g >= r + 40 && g >= b + 40 && r <= 200 && b <= 120;

    public static RgbImage ThresholdBrightText(RgbImage src, int threshold = PanelTextThreshold)
    {
        int w = src.Width, h = src.Height;
        var bgra = new byte[w * h * 4];
        for (int i = 0, p = 0; i < w * h; i++, p += 4)
        {
            byte v = Math.Max(src.Bgra[p + 2], Math.Max(src.Bgra[p + 1], src.Bgra[p]));
            byte val = v >= threshold ? (byte)255 : (byte)0;
            bgra[p] = bgra[p + 1] = bgra[p + 2] = val;
            bgra[p + 3] = 255;
        }
        return new RgbImage(w, h, bgra);
    }

    /// <summary>
    /// 1D horizontal morphological white top-hat over max(R,G,B). Radius 6 still swallows wide sky when the lime header is not found; the panel-threshold path is preferred for muted grey HUD text.
    /// </summary>
    public static RgbImage IsolateBrightHudText(RgbImage src, int radius = 6, int noiseFloor = 24)
    {
        int w = src.Width, h = src.Height;
        var v = new byte[w * h];
        for (int i = 0, p = 0; i < v.Length; i++, p += 4)
            v[i] = Math.Max(src.Bgra[p + 2], Math.Max(src.Bgra[p + 1], src.Bgra[p]));

        var er = new byte[w];
        var diff = new byte[w * h];
        int maxDiff = 0;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                byte m = 255;
                int x0 = Math.Max(0, x - radius), x1 = Math.Min(w - 1, x + radius);
                for (int k = x0; k <= x1; k++)
                    if (v[row + k] < m) m = v[row + k];
                er[x] = m;
            }
            for (int x = 0; x < w; x++)
            {
                byte m = 0;
                int x0 = Math.Max(0, x - radius), x1 = Math.Min(w - 1, x + radius);
                for (int k = x0; k <= x1; k++)
                    if (er[k] > m) m = er[k];
                int d = v[row + x] - m;
                byte dv = d > noiseFloor ? (byte)d : (byte)0;
                diff[row + x] = dv;
                if (dv > maxDiff) maxDiff = dv;
            }
        }

        int denom = Math.Max(40, maxDiff);
        var bgra = new byte[w * h * 4];
        for (int i = 0, p = 0; i < diff.Length; i++, p += 4)
        {
            byte val = (byte)Math.Clamp(diff[i] * 255 / denom, 0, 255);
            bgra[p] = bgra[p + 1] = bgra[p + 2] = val;
            bgra[p + 3] = 255;
        }
        return new RgbImage(w, h, bgra);
    }
}
