using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Compass;

/// <summary>
/// 1.8.2: live compass heading from raw mouse movement instead of screen-pixel sampling.
/// Every position screenshot snaps the heading to its exact yaw; between screenshots, raw horizontal mouse
/// counts (only while Tarkov is in front and the cursor is hidden, i.e. the player is looking around) turn the
/// heading by <c>counts × degrees per count</c>. Pure logic, no OS calls, so it is unit-tested.
/// </summary>
public sealed class MouseHeadingTracker
{
    public const double DefaultDegreesPerCount = 0.05;
    public const double MinDegreesPerCount = 0.002;
    public const double MaxDegreesPerCount = 1.0;

    private double _heading;
    private bool _anchored;
    private double _dpc = DefaultDegreesPerCount;

    public double Heading => _heading;
    public bool Anchored => _anchored;
    public bool Invert { get; set; }

    public double DegreesPerCount
    {
        get => _dpc;
        set => _dpc = ClampDpc(value);
    }

    public static double ClampDpc(double v) =>
        !double.IsFinite(v) || v <= 0 ? DefaultDegreesPerCount : Math.Clamp(v, MinDegreesPerCount, MaxDegreesPerCount);

    /// <summary>Counts accumulated since the last screenshot anchor (signed, after invert), for calibration.</summary>
    public long CountsSinceAnchor { get; private set; }
    /// <summary>False when the gate failed while the mouse moved since the anchor (menu, alt-tab): don't calibrate on it.</summary>
    public bool CleanSinceAnchor { get; private set; } = true;
    /// <summary>Heading at the last anchor.</summary>
    public double AnchorHeading { get; private set; }
    public string? AnchorMap { get; private set; }
    public DateTimeOffset AnchorAt { get; private set; }

    /// <summary>A new screenshot: exact heading. Returns the finished interval (for calibration) before resetting it.</summary>
    public CalibrationInterval Snap(double yaw, string? map, DateTimeOffset at)
    {
        var prev = new CalibrationInterval(_anchored, AnchorHeading, MapTransform.Normalize(yaw), CountsSinceAnchor, CleanSinceAnchor, AnchorMap, map, at - AnchorAt);
        _heading = AnchorHeading = MapTransform.Normalize(yaw);
        _anchored = true;
        CountsSinceAnchor = 0;
        CleanSinceAnchor = true;
        AnchorMap = map;
        AnchorAt = at;
        return prev;
    }

    /// <summary>
    /// Raw relative mouse movement. <paramref name="gateOpen"/> = Tarkov in front and cursor hidden.
    /// Returns true when the heading changed.
    /// </summary>
    public bool OnMouseDelta(int dx, bool gateOpen)
    {
        if (dx == 0) return false;
        if (!gateOpen) { CleanSinceAnchor = false; return false; }
        if (!_anchored) return false;
        int signed = Invert ? -dx : dx;
        CountsSinceAnchor += signed;
        _heading = MapTransform.Normalize(_heading + signed * _dpc);
        return true;
    }

    /// <summary>Forget the anchor (raid ended / compass turned off).</summary>
    public void Reset()
    {
        _anchored = false;
        CountsSinceAnchor = 0;
        CleanSinceAnchor = true;
    }
}

/// <summary>What happened between the previous screenshot anchor and the new one.</summary>
public readonly record struct CalibrationInterval(
    bool HadAnchor, double AnchorYaw, double NewYaw, long Counts, bool Clean, string? FromMap, string? ToMap, TimeSpan Elapsed);

/// <summary>
/// 1.8.2: learns degrees-per-count from consecutive screenshots: the exact yaw change between them divided by the
/// raw mouse counts gathered in between. Only clean intervals count (cursor hidden and Tarkov in front the whole
/// time, same map, enough turning), and outliers (ADS sensitivity, freelook, spinning past 180°) are rejected.
/// </summary>
public sealed class MouseCalibration
{
    public const long MinCounts = 150;
    public const double MinTurnDegrees = 15;
    public const double MaxTurnDegrees = 170;
    public static readonly TimeSpan MaxInterval = TimeSpan.FromMinutes(3);
    /// <summary>With an established value, a sample further than this ratio away is treated as an outlier.</summary>
    public const double OutlierRatio = 1.6;
    /// <summary>Share of the new sample blended in once established.</summary>
    public const double Blend = 0.35;

    private readonly List<double> _bootstrap = new();
    public bool Established { get; private set; }
    public int Accepted { get; private set; }
    public string LastReason { get; private set; } = "";

    public MouseCalibration(bool established) { Established = established; }

    /// <summary>Signed shortest turn from a to b, in (−180, 180].</summary>
    public static double SignedTurn(double fromYaw, double toYaw) => CompassMath.RelativeBearing(fromYaw, toYaw);

    /// <summary>
    /// Offers one interval. Returns the new degrees-per-count when it changed, otherwise null.
    /// </summary>
    public double? Offer(CalibrationInterval iv, double current)
    {
        if (!iv.HadAnchor) return Reject("first screenshot");
        if (!iv.Clean) return Reject("cursor was visible or Tarkov not in front");
        if (!string.Equals(iv.FromMap ?? "", iv.ToMap ?? "", StringComparison.OrdinalIgnoreCase)) return Reject("map changed");
        if (iv.Elapsed > MaxInterval || iv.Elapsed < TimeSpan.Zero) return Reject("screenshots too far apart");
        if (Math.Abs(iv.Counts) < MinCounts) return Reject("too little mouse movement");
        double turn = SignedTurn(iv.AnchorYaw, iv.NewYaw); // exact yaw change between the two screenshots
        if (Math.Abs(turn) < MinTurnDegrees) return Reject("turn too small");
        if (Math.Abs(turn) > MaxTurnDegrees) return Reject("turn too large");
        if (Math.Sign(turn) != Math.Sign(iv.Counts)) return Reject("mouse and turn directions disagree");
        double sample = Math.Abs(turn) / Math.Abs(iv.Counts);
        if (sample < MouseHeadingTracker.MinDegreesPerCount || sample > MouseHeadingTracker.MaxDegreesPerCount) return Reject("outside sane range");

        if (!Established)
        {
            _bootstrap.Add(sample);
            Accepted++;
            if (_bootstrap.Count < 2) { LastReason = "first sample, waiting for a second"; return sample; }
            var sorted = _bootstrap.OrderBy(x => x).ToList();
            double med = sorted[sorted.Count / 2];
            // two samples far apart: keep collecting
            if (sorted[^1] / sorted[0] > OutlierRatio) { if (_bootstrap.Count > 4) _bootstrap.RemoveAt(0); LastReason = "samples disagree, collecting more"; return null; }
            Established = true;
            LastReason = "calibrated";
            return med;
        }

        double ratio = sample > current ? sample / current : current / sample;
        if (ratio > OutlierRatio) return Reject("outlier");
        Accepted++;
        LastReason = "refined";
        return current + (sample - current) * Blend;
    }

    private double? Reject(string why) { LastReason = why; return null; }
}
