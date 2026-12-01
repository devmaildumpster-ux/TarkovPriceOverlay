using TarkovOverlay.Core.Detection;

namespace TarkovOverlay.Maps.Compass;

/// <summary>Result of a 1-D horizontal shift estimate between two frames of a thin screen strip.</summary>
public readonly record struct ShiftResult(double Dx, double Confidence, double Contrast, bool Accepted);

/// <summary>
/// Estimates how many pixels the world moved horizontally between two grayscale column-profiles, using
/// normalized cross-correlation with a parabolic sub-pixel peak and a contrast / confidence gate.
///
/// Sign: <see cref="ShiftResult.Dx"/> is the displacement of image features (new_x ≈ old_x + Dx). A player
/// turning right makes the world slide left, so Dx is negative and
/// <see cref="CompassMath.YawDeltaFromShift"/> returns a positive yaw change.
/// </summary>
public static class HorizontalShift
{
    public const double DefaultMinConfidence = 0.58;
    public const double DefaultMinContrast = 8;
    public const double DefaultSecondPeakRatio = 0.92;

    public static float[] ColumnProfile(RgbImage img)
    {
        var p = new float[img.Width];
        if (img.Height <= 0) return p;
        for (int x = 0; x < img.Width; x++)
        {
            double s = 0;
            for (int y = 0; y < img.Height; y++)
            {
                var (r, g, b) = img.Get(x, y);
                s += 0.299 * r + 0.587 * g + 0.114 * b;
            }
            p[x] = (float)(s / img.Height);
        }
        return p;
    }

    public static double Contrast(float[] profile)
    {
        if (profile.Length == 0) return 0;
        double mean = 0;
        foreach (var v in profile) mean += v;
        mean /= profile.Length;
        double var = 0;
        foreach (var v in profile) { double d = v - mean; var += d * d; }
        return Math.Sqrt(var / profile.Length);
    }

    /// <summary>
    /// Finds Dx such that curr[i] ≈ prev[i − Dx] (features in the new frame sit Dx pixels to the right of where
    /// they were). Rejects low-contrast or ambiguous (flat / double-peaked) correlations instead of jumping.
    /// </summary>
    public static ShiftResult Estimate(float[] prev, float[] curr, int? maxLag = null, double minConfidence = DefaultMinConfidence, double minContrast = DefaultMinContrast)
    {
        int n = Math.Min(prev.Length, curr.Length);
        if (n < 16) return new ShiftResult(0, 0, 0, false);
        double contrast = Math.Min(Contrast(prev), Contrast(curr));
        if (contrast < minContrast) return new ShiftResult(0, 0, contrast, false);

        int lagMax = maxLag ?? Math.Max(8, n / 3);
        lagMax = Math.Min(lagMax, n - 8);

        // Lag L means curr[i] ≈ prev[i + L] over the overlap; feature displacement Dx = −L.
        // The main lobe (lags next to the peak) is expected to also be high; only a *distant*
        // second peak of similar height is treated as ambiguous (repeating scenery, HUD flicker).
        double best = double.NegativeInfinity, second = double.NegativeInfinity;
        int bestL = 0, secondL = int.MinValue;
        for (int L = -lagMax; L <= lagMax; L++)
        {
            double ncc = Ncc(prev, curr, n, L);
            if (ncc > best) { second = best; secondL = bestL; best = ncc; bestL = L; }
            else if (ncc > second) { second = ncc; secondL = L; }
        }
        if (best < minConfidence) return new ShiftResult(-bestL, best, contrast, false);
        if (second > 0 && best > 0 && Math.Abs(secondL - bestL) > 2 && second / best > DefaultSecondPeakRatio)
            return new ShiftResult(-bestL, best, contrast, false);

        double sub = Subpixel(prev, curr, n, bestL, lagMax);
        double dx = -(bestL + sub);
        return new ShiftResult(dx, best, contrast, true);
    }

    private static double Ncc(float[] prev, float[] curr, int n, int lag)
    {
        int i0 = Math.Max(0, -lag), i1 = Math.Min(n, n - lag);
        int count = i1 - i0;
        if (count < 8) return double.NegativeInfinity;
        double mp = 0, mc = 0;
        for (int i = i0; i < i1; i++) { mp += prev[i + lag]; mc += curr[i]; }
        mp /= count; mc /= count;
        double num = 0, vp = 0, vc = 0;
        for (int i = i0; i < i1; i++)
        {
            double a = prev[i + lag] - mp, b = curr[i] - mc;
            num += a * b; vp += a * a; vc += b * b;
        }
        double den = Math.Sqrt(vp * vc);
        return den < 1e-9 ? double.NegativeInfinity : num / den;
    }

    /// <summary>Parabolic interpolation around the integer peak, in lag units.</summary>
    private static double Subpixel(float[] prev, float[] curr, int n, int peak, int lagMax)
    {
        if (peak <= -lagMax || peak >= lagMax) return 0;
        double ym = Ncc(prev, curr, n, peak - 1);
        double y0 = Ncc(prev, curr, n, peak);
        double yp = Ncc(prev, curr, n, peak + 1);
        double denom = ym - 2 * y0 + yp;
        if (Math.Abs(denom) < 1e-9 || double.IsInfinity(ym) || double.IsInfinity(yp)) return 0;
        var d = 0.5 * (ym - yp) / denom;
        return Math.Clamp(d, -0.5, 0.5);
    }
}

/// <summary>Running yaw estimate: snap to a screenshot heading, then advance with accepted frame-to-frame shifts.</summary>
public sealed class HeadingTracker
{
    private float[]? _prev;
    private int _misses;
    private double _lastDelta;

    public double Heading { get; private set; }
    public ShiftResult LastShift { get; private set; }

    /// <summary>Set the heading from a PrtScn snapshot and forget the previous frame so tracking starts clean.</summary>
    public void Snap(double yaw)
    {
        Heading = MapTransformNorm(yaw);
        _prev = null;
        _misses = 0;
        _lastDelta = 0;
        LastShift = default;
    }

    public bool TryAdvance(float[] profile, double horizontalFov, out ShiftResult shift)
    {
        shift = default;
        if (profile.Length < 16) return false;
        if (_prev == null) { _prev = profile; return false; }
        shift = HorizontalShift.Estimate(_prev, profile);
        LastShift = shift;
        if (!shift.Accepted)
        {
            // After a few rejected frames (dark wall, huge flick) take the new frame as the reference so we can recover.
            if (++_misses >= 3) { _prev = profile; _misses = 0; }
            return false;
        }
        _misses = 0;
        _prev = profile;
        var dYaw = CompassMath.YawDeltaFromShift(shift.Dx, profile.Length, horizontalFov);
        // Light smoothing on the delta: 85% this frame, 15% the last accepted delta. Stays responsive, damps jitter.
        var mixed = dYaw * 0.85 + _lastDelta * 0.15;
        _lastDelta = dYaw;
        Heading = MapTransformNorm(Heading + mixed);
        return true;
    }

    private static double MapTransformNorm(double yaw)
    {
        yaw %= 360.0;
        if (yaw < 0) yaw += 360.0;
        if (Math.Abs(yaw - 360.0) < 1e-9) yaw = 0;
        return yaw;
    }
}
