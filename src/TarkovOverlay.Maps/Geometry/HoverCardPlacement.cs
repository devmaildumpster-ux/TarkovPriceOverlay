namespace TarkovOverlay.Maps.Geometry;

/// <summary>
/// 1.6.3: places the map's hover card (wiki pictures, document screenshots, or the plain text tooltip)
/// next to the cursor, inside the viewport, and off the marker when there is room. A single card is
/// used when pictures are shown, so it cannot cover a second tooltip.
/// </summary>
public static class HoverCardPlacement
{
    public const double DefaultGapX = 16;
    public const double DefaultGapY = 12;
    public const double DefaultMargin = 6;

    /// <summary>
    /// Top-left of a <paramref name="cardW"/>×<paramref name="cardH"/> card, in the same coordinate space
    /// as the viewport (0,0)–(<paramref name="viewW"/>,<paramref name="viewH"/>) and the cursor
    /// (<paramref name="anchorX"/>,<paramref name="anchorY"/>). Prefers below-right of the cursor,
    /// then below-left, above-right, above-left; falls back to a clamped below-right if nothing else fits.
    /// When <paramref name="avoid"/> is set (the marker), a candidate that would cover it is skipped if
    /// another on-screen choice does not.
    /// </summary>
    public static (double X, double Y) Place(
        double cardW, double cardH,
        double anchorX, double anchorY,
        double viewW, double viewH,
        MapRect? avoid = null,
        double? gapX = null, double? gapY = null, double? margin = null)
    {
        cardW = Math.Max(0, cardW);
        cardH = Math.Max(0, cardH);
        double gx = gapX ?? DefaultGapX, gy = gapY ?? DefaultGapY, m = Math.Max(0, margin ?? DefaultMargin);

        var candidates = new[]
        {
            (anchorX + gx, anchorY + gy),                 // below-right (default, same side as the old tooltips)
            (anchorX - gx - cardW, anchorY + gy),         // below-left
            (anchorX + gx, anchorY - gy - cardH),         // above-right
            (anchorX - gx - cardW, anchorY - gy - cardH), // above-left
        };

        (double X, double Y)? fallback = null;
        foreach (var (rawX, rawY) in candidates)
        {
            var (x, y) = Clamp(rawX, rawY, cardW, cardH, viewW, viewH, m);
            fallback ??= (x, y);
            // Only accept a candidate that already sits inside the viewport. A below-right box that
            // had to be shoved left to stay on screen would cover the cursor (and the old text tooltip).
            if (!Fits(rawX, rawY, cardW, cardH, viewW, viewH, m)) continue;
            if (avoid is { } a && Overlaps(rawX, rawY, cardW, cardH, a)) continue;
            return (rawX, rawY);
        }
        return fallback!.Value;
    }

    /// <summary>True when the two axis-aligned rectangles share any interior or edge area.</summary>
    public static bool Overlaps(double x, double y, double w, double h, MapRect r) =>
        w > 0 && h > 0 && r.Width > 0 && r.Height > 0
        && x < r.Right && x + w > r.X && y < r.Bottom && y + h > r.Y;

    /// <summary>True when the card lies entirely in the padded viewport.</summary>
    public static bool Fits(double x, double y, double w, double h, double viewW, double viewH, double margin = DefaultMargin) =>
        x >= margin - 1e-9 && y >= margin - 1e-9
        && x + w <= viewW - margin + 1e-9 && y + h <= viewH - margin + 1e-9;

    public static (double X, double Y) Clamp(double x, double y, double cardW, double cardH, double viewW, double viewH, double margin = DefaultMargin)
    {
        return (Clamp1(x, cardW, viewW, margin), Clamp1(y, cardH, viewH, margin));
    }

    private static double Clamp1(double v, double size, double view, double margin)
    {
        double min = margin, max = view - size - margin;
        if (max < min) return margin; // card is larger than the padded viewport: pin to the top/left pad
        return Math.Clamp(v, min, max);
    }
}
