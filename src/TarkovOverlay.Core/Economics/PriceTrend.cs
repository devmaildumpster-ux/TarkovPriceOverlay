using System.Globalization;

namespace TarkovOverlay.Core.Economics;

public enum TrendMove { Flat, Up, Down }

/// <summary>How far the move is from normal; drives how strongly the card shows it.</summary>
public enum TrendStrength { Quiet, Notable, Big }

/// <summary>
/// Flea price trend from tarkov.dev's changeLast48hPercent (the 24h average now against about 48h ago), plus an
/// optional 7-day comparison from the price history. Pure formatting/classification so it can be unit tested.
/// </summary>
public static class PriceTrend
{
    /// <summary>Moves smaller than this are shown quietly.</summary>
    public const double NotablePercent = 5;
    /// <summary>Moves at least this big are highlighted.</summary>
    public const double BigPercent = 10;
    /// <summary>Beyond this the feed value is treated as noise (a near-zero old price) and not shown.</summary>
    public const double MaxSanePercent = 1000;

    public static bool IsUsable(double? pct) => pct is { } p && double.IsFinite(p) && Math.Abs(p) <= MaxSanePercent;

    public static TrendMove Move(double pct) => pct >= NotablePercent ? TrendMove.Up : pct <= -NotablePercent ? TrendMove.Down : TrendMove.Flat;

    public static TrendStrength Strength(double pct) => Math.Abs(pct) >= BigPercent ? TrendStrength.Big : Math.Abs(pct) >= NotablePercent ? TrendStrength.Notable : TrendStrength.Quiet;

    /// <summary>"▲ +28% vs 48h", "▼ -22% vs 48h", or "±3% vs 48h" for small moves. Null when the value is missing or not sane.</summary>
    public static string? Format48h(double? pct)
    {
        if (!IsUsable(pct)) return null;
        double p = pct!.Value;
        string n = Math.Abs(p) < 0.5 ? "0%" : p.ToString("+0;-0", CultureInfo.InvariantCulture) + "%";
        return Move(p) switch
        {
            TrendMove.Up => $"▲ {n} vs 48h",
            TrendMove.Down => $"▼ {n} vs 48h",
            _ => $"± {n.TrimStart('+')} vs 48h",
        };
    }

    /// <summary>Percent difference of <paramref name="current"/> against the average of the 7-day history points. Null without data.</summary>
    public static double? Versus7d(double? current, IEnumerable<double?> historyAverages)
    {
        if (current is not > 0) return null;
        var vals = historyAverages.Where(v => v is > 0).Select(v => v!.Value).ToList();
        if (vals.Count < 2) return null;
        double avg = vals.Average();
        if (avg <= 0) return null;
        return (current.Value - avg) / avg * 100;
    }

    /// <summary>"▲ +14% vs 7d avg" etc. Null without data.</summary>
    public static string? Format7d(double? pct)
    {
        var s = Format48h(pct);
        return s?.Replace("vs 48h", "vs 7d avg");
    }
}
