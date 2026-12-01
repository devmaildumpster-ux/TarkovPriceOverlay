using TarkovOverlay.Core.Detection;

namespace TarkovOverlay.Core.Matching;

/// <summary>
/// 1.6.1: colour- and structure-aware comparison of a highlighted stash cell against a tarkov.dev
/// item icon. Corners are masked so Tarkov's short-name, stack count, FIR and insured marks do not
/// dominate the score. Colour is kept (ammo tip paint matters: brass FMJ vs black-tip M995 vs green M855).
/// </summary>
public static class IconVisualComparer
{
    public const int Grid = 4;
    public const int HistBins = 4;

    public sealed record Features(float[] Hist, float[] GridRgb, float[] Edges, int Width, int Height);

    /// <summary>
    /// Pixels to ignore: top-right short name, bottom-right stack/durability, bottom-left FIR / insured.
    /// </summary>
    public static bool[] ChromeMask(int w, int h)
    {
        var m = new bool[w * h];
        void Stamp(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Clamp(x0, 0, w); y0 = Math.Clamp(y0, 0, h);
            x1 = Math.Clamp(x1, 0, w); y1 = Math.Clamp(y1, 0, h);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                    m[y * w + x] = true;
        }
        // Keep the centre (and ammo tip, which sits in the upper-middle) intact.
        Stamp((int)(w * 0.58), 0, w, (int)Math.Ceiling(h * 0.28));             // top-right short name
        Stamp((int)(w * 0.62), (int)(h * 0.68), w, h);                         // bottom-right stack
        Stamp(0, (int)(h * 0.70), (int)Math.Ceiling(w * 0.28), h);             // bottom-left FIR / insured
        return m;
    }

    public static Features Extract(RgbImage src, bool maskChrome = true)
    {
        // Work at a stable size so a 64 px cell and a 64 px catalog icon line up.
        const int size = 64;
        var img = src.Width == size && src.Height == size ? src : src.Resize(size, size);
        var mask = maskChrome ? ChromeMask(img.Width, img.Height) : new bool[img.Width * img.Height];
        int w = img.Width, h = img.Height;
        var hist = new float[HistBins * HistBins * HistBins];
        var grid = new float[Grid * Grid * 3];
        var gridN = new int[Grid * Grid];
        var edges = new float[6];
        var luma = new float[w * h];
        var fg = new bool[w * h];
        int n = 0, fgN = 0;
        // First pass: luma + a foreground mask so the stash / catalog backdrop does not
        // drown a small coloured subject (a 5.56 mm bullet's brass or painted tip).
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (mask[y * w + x]) continue;
                var (r, g, b) = img.Get(x, y);
                int lum = (r * 2 + g * 3 + b) / 6;
                luma[y * w + x] = lum;
                int chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                // Backdrop is a flat dark grey; artwork is either brighter, darker-black, or tinted.
                if (chroma >= 18 || lum >= 55 || lum <= 18) { fg[y * w + x] = true; fgN++; }
            }
        bool useFg = fgN >= 24;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (mask[y * w + x]) continue;
                if (useFg && !fg[y * w + x]) continue;
                var (r, g, b) = img.Get(x, y);
                int br = Math.Min(HistBins - 1, r * HistBins / 256);
                int bg = Math.Min(HistBins - 1, g * HistBins / 256);
                int bb = Math.Min(HistBins - 1, b * HistBins / 256);
                hist[(br * HistBins + bg) * HistBins + bb] += 1;
                int gx = Math.Min(Grid - 1, x * Grid / w), gy = Math.Min(Grid - 1, y * Grid / h);
                int gi = gy * Grid + gx;
                grid[gi * 3] += r; grid[gi * 3 + 1] += g; grid[gi * 3 + 2] += b;
                gridN[gi]++;
                n++;
            }
        if (n > 0)
            for (int i = 0; i < hist.Length; i++) hist[i] /= n;
        for (int i = 0; i < gridN.Length; i++)
        {
            if (gridN[i] == 0) continue;
            grid[i * 3] /= gridN[i] * 255f;
            grid[i * 3 + 1] /= gridN[i] * 255f;
            grid[i * 3 + 2] /= gridN[i] * 255f;
        }

        // Sobel magnitude on luma, 6-bin histogram (unmasked pixels only).
        int en = 0;
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                if (mask[y * w + x]) continue;
                float gx = -luma[(y - 1) * w + (x - 1)] + luma[(y - 1) * w + (x + 1)]
                         - 2 * luma[y * w + (x - 1)] + 2 * luma[y * w + (x + 1)]
                         - luma[(y + 1) * w + (x - 1)] + luma[(y + 1) * w + (x + 1)];
                float gy = -luma[(y - 1) * w + (x - 1)] - 2 * luma[(y - 1) * w + x] - luma[(y - 1) * w + (x + 1)]
                         + luma[(y + 1) * w + (x - 1)] + 2 * luma[(y + 1) * w + x] + luma[(y + 1) * w + (x + 1)];
                float mag = MathF.Sqrt(gx * gx + gy * gy);
                int bin = Math.Clamp((int)(mag / 40), 0, 5);
                edges[bin] += 1;
                en++;
            }
        if (en > 0)
            for (int i = 0; i < edges.Length; i++) edges[i] /= en;

        return new Features(hist, grid, edges, src.Width, src.Height);
    }

    /// <summary>Similarity in 0..1. Colour (histogram + spatial grid) is weighted above edges so ammo tip paint is decisive.</summary>
    public static double Score(Features a, Features b)
    {
        double hist = Bhattacharyya(a.Hist, b.Hist);
        double grid = 1 - Math.Min(1, GridDistance(a.GridRgb, b.GridRgb));
        double edge = Bhattacharyya(a.Edges, b.Edges);
        return 0.40 * hist + 0.45 * grid + 0.15 * edge;
    }

    public static double ScoreImages(RgbImage a, RgbImage b, bool maskChrome = true)
        => Score(Extract(a, maskChrome), Extract(b, maskChrome));

    private static double Bhattacharyya(float[] a, float[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        double s = 0;
        for (int i = 0; i < n; i++) s += Math.Sqrt((double)a[i] * b[i]);
        return Math.Clamp(s, 0, 1);
    }

    private static double GridDistance(float[] a, float[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        double s = 0;
        for (int i = 0; i < n; i++)
        {
            double d = a[i] - b[i];
            s += d * d;
        }
        return Math.Sqrt(s / Math.Max(1, n));
    }
}
