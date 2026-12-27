using TarkovOverlay.Core.Catalog;

namespace TarkovOverlay.Core.Economics;

/// <summary>Direction of the 7-day change, used to colour the sparkline.</summary>
public enum SparkDirection { Flat, Up, Down }

/// <summary>A sparkline ready to draw: points in a 0..1 × 0..1 box (y grows downwards), the 7-day change and its direction.</summary>
public sealed record SparklineData(IReadOnlyList<(double X, double Y)> Points, double ChangePercent, SparkDirection Direction)
{
    public string ChangeText => PriceSparkline.FormatChange(ChangePercent);
    public string Currency { get; init; } = "RUB";
}

/// <summary>
/// 1.9.0-beta.1: poe.ninja-style 7-day price sparkline for the hover card. Pure functions, unit tested.
/// </summary>
public static class PriceSparkline
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);
    /// <summary>Changes smaller than this (percent) count as flat.</summary>
    public const double FlatPercent = 1.0;
    /// <summary>Most points drawn; longer series are thinned evenly (first and last kept).</summary>
    public const int MaxPoints = 60;

    /// <summary>Points from the last 7 days with a usable average price, oldest first.</summary>
    public static List<(DateTimeOffset Time, double Price)> Week(IEnumerable<FeedParser.PricePoint>? points, DateTimeOffset now)
    {
        if (points == null) return new();
        var since = now - Window;
        // Use only the latest uninterrupted currency segment, including points that only carry a minimum price.
        return FleaCurrency.Consistent(points.Where(p => p.Time <= now.AddHours(1) && (p.Average is > 0 || p.Min is > 0)))
            .Where(p => p.Time >= since && p.Time <= now.AddHours(1) && p.Average is > 0)
            .OrderBy(p => p.Time)
            .Select(p => (p.Time, (double)p.Average!.Value))
            .ToList();
    }

    /// <summary>Builds the sparkline, or null when there are fewer than 2 usable points.</summary>
    public static SparklineData? Build(IEnumerable<FeedParser.PricePoint>? points, DateTimeOffset now, string? currency = null)
    {
        if (points == null) return null;
        var list = points.ToList();
        if (currency != null)
        {
            var latest = FleaCurrency.Consistent(list.Where(p => p.Time <= now.AddHours(1) && (p.Average is > 0 || p.Min is > 0)));
            if (latest.Count == 0 || (latest[^1].Currency ?? "RUB") != currency) return null;
        }
        var data = Build(Week(list, now));
        if (data == null) return null;
        var current = FleaCurrency.Consistent(list.Where(p => p.Time <= now.AddHours(1) && (p.Average is > 0 || p.Min is > 0)));
        return data with { Currency = current.Count > 0 ? current[^1].Currency ?? "RUB" : "RUB" };
    }

    public static SparklineData? Build(IReadOnlyList<(DateTimeOffset Time, double Price)> week)
    {
        if (week.Count < 2) return null;
        var series = Thin(week, MaxPoints);
        double first = series[0].Price, last = series[^1].Price;
        double change = first > 0 ? (last - first) / first * 100.0 : 0;
        if (!double.IsFinite(change)) change = 0;

        double t0 = series[0].Time.UtcTicks, t1 = series[^1].Time.UtcTicks;
        double min = series.Min(p => p.Price), max = series.Max(p => p.Price);
        double span = max - min;
        var pts = new List<(double X, double Y)>(series.Count);
        for (int i = 0; i < series.Count; i++)
        {
            double x = t1 > t0 ? (series[i].Time.UtcTicks - t0) / (t1 - t0) : (double)i / (series.Count - 1);
            // all-identical prices: a flat line through the middle, no division by zero
            double y = span > 0 ? 1.0 - (series[i].Price - min) / span : 0.5;
            pts.Add((Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1)));
        }
        var dir = Math.Abs(change) < FlatPercent ? SparkDirection.Flat : change > 0 ? SparkDirection.Up : SparkDirection.Down;
        return new SparklineData(pts, change, dir);
    }

    private static List<(DateTimeOffset Time, double Price)> Thin(IReadOnlyList<(DateTimeOffset Time, double Price)> s, int max)
    {
        if (s.Count <= max) return s.ToList();
        var outp = new List<(DateTimeOffset, double)>(max);
        for (int i = 0; i < max; i++)
            outp.Add(s[(int)Math.Round((double)i * (s.Count - 1) / (max - 1))]);
        return outp;
    }

    /// <summary>"+14% 7d", "-8% 7d", "± 0% 7d".</summary>
    public static string FormatChange(double pct)
    {
        if (!double.IsFinite(pct)) pct = 0;
        double a = Math.Abs(pct);
        string n = a >= 10 ? Math.Round(a).ToString("0", System.Globalization.CultureInfo.InvariantCulture)
            : Math.Round(a, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        if (a < 0.5) return "± 0% 7d";
        return (pct > 0 ? "+" : "-") + n + "% 7d";
    }
}
