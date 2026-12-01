using TarkovOverlay.Maps.Geometry;

namespace TarkovOverlay.Maps.Docs;

/// <summary>A tarkov.dev spawn position matched to a community map marker (its screenshot and description).</summary>
public sealed record DocMatch(int SpawnIndex, DocsMapMarker Marker, double ErrorMeters, int Model);

public sealed record DocMatchResult(IReadOnlyList<DocMatch> Matches, int Models, string Note);

/// <summary>
/// Pairs tarkov.dev document spawn positions (game metres, x/z) with the markers of the community Tarkov Documents Map,
/// whose positions are pixels on that site's own hand-made map picture (with zoomed-in building insets). There is no
/// published transform between the two, so it is recovered from the points themselves:
/// RANSAC over pairs of same-type points proposes similarity transforms (with or without a mirror), the best one is
/// refined by least squares (affine) on its inliers, matched points are removed, and the search repeats for building
/// insets drawn elsewhere on the picture. Only pairs within <see cref="MaxErrorMeters"/> of each other count, every
/// marker is used once, and a later (inset) model needs <see cref="MinInsetInliers"/> agreeing points, so a spot is
/// left unmatched rather than paired with a wrong screenshot.
/// </summary>
public static class DocSpawnMatcher
{
    public const double MaxErrorMeters = 2.5;
    public const int MinPrimaryInliers = 8;
    public const int MinInsetInliers = 5;
    private const int Pairs = 60;

    public static DocMatchResult Match(IReadOnlyList<(Vec3 Position, IReadOnlyList<DocKind> Kinds)> spawns, IReadOnlyList<DocsMapMarker> markers, int seed = 1)
    {
        int na = spawns.Count, nb = markers.Count;
        if (na < MinPrimaryInliers || nb < MinPrimaryInliers)
            return new DocMatchResult(Array.Empty<DocMatch>(), 0, "too few spots to line the two maps up");
        var A = spawns.Select(s => (s.Position.X, s.Position.Z)).ToArray();
        var B = markers.Select(m => (m.X, m.Y)).ToArray();
        var same = new bool[na, nb];
        for (int i = 0; i < na; i++)
            for (int j = 0; j < nb; j++)
                same[i, j] = markers[j].Kinds.Any(k => spawns[i].Kinds.Contains(k));

        var activeA = Enumerable.Repeat(true, na).ToArray();
        var activeB = Enumerable.Repeat(true, nb).ToArray();
        var rng = new Random(seed);
        var matches = new List<DocMatch>();
        int models = 0;
        int[]? refls = null;
        while (true)
        {
            var fit = FitOne(A, B, same, activeA, activeB, refls ?? new[] { 1, -1 }, rng, models == 0 ? MinPrimaryInliers : MinInsetInliers, primary: models == 0);
            if (fit == null) break;
            models++;
            refls = new[] { fit.Value.Refl }; // insets are drawn in the same orientation as the main picture
            foreach (var (i, j, err) in fit.Value.Good)
            {
                activeA[i] = false; activeB[j] = false;
                matches.Add(new DocMatch(i, markers[j], err, models));
            }
        }
        return new DocMatchResult(matches.OrderBy(m => m.SpawnIndex).ToList(), models,
            $"{matches.Count} of {na} spots matched to a screenshot ({models} map region{(models == 1 ? "" : "s")})");
    }

    private readonly record struct Fit(double[] M, List<(int I, int J, double Err)> Good, int Refl);

    private static Fit? FitOne((double X, double Z)[] A, (double X, double Y)[] B, bool[,] same, bool[] activeA, bool[] activeB, int[] refls, Random rng, int minInliers, bool primary)
    {
        var ia = Enumerable.Range(0, A.Length).Where(i => activeA[i]).ToList();
        if (ia.Count < minInliers) return null;
        double ext = Math.Max(ia.Max(i => A[i].X) - ia.Min(i => A[i].X), ia.Max(i => A[i].Z) - ia.Min(i => A[i].Z));
        var pairs = new List<(int, int)>();
        for (int x = 0; x < ia.Count; x++)
            for (int y = x + 1; y < ia.Count; y++)
                if (Dist(A[ia[x]], A[ia[y]]) > Math.Max(3, 0.1 * ext)) pairs.Add((ia[x], ia[y]));
        Shuffle(pairs, rng);
        if (pairs.Count > Pairs) pairs.RemoveRange(Pairs, pairs.Count - Pairs);
        if (!primary)
        {
            // Insets show one building: also seed from each leftover spot's nearest neighbours, so spawns the site
            // doesn't list (spread over the whole map) can't crowd a small cluster out of the sample.
            var seen = new HashSet<(int, int)>(pairs);
            var local = new List<(int, int)>();
            foreach (var i in ia)
                foreach (var j in ia.Where(j => j != i && Dist(A[i], A[j]) > 3).OrderBy(j => Dist(A[i], A[j])).Take(4))
                    if (seen.Add((Math.Min(i, j), Math.Max(i, j)))) local.Add((Math.Min(i, j), Math.Max(i, j)));
            Shuffle(local, rng);
            pairs.AddRange(local.Take(Pairs * 2));
        }

        bool Ok(int i, int j) => activeA[i] && activeB[j] && same[i, j];
        var hyps = new List<(int Inl, int Order, double[] M, int Refl)>();
        foreach (var (i1, i2) in pairs)
            for (int j1 = 0; j1 < B.Length; j1++)
            {
                if (!Ok(i1, j1)) continue;
                for (int j2 = 0; j2 < B.Length; j2++)
                {
                    if (j2 == j1 || !Ok(i2, j2)) continue;
                    foreach (var refl in refls)
                    {
                        var m = Similarity(A[i1], A[i2], B[j1], B[j2], refl);
                        if (m == null) continue;
                        int inl = Inliers(m, A, B, ia, Ok, 4);
                        if (inl >= 3) hyps.Add((inl, hyps.Count, m, refl));
                    }
                }
            }
        Fit? best = null;
        foreach (var h in hyps.OrderByDescending(h => h.Inl).ThenBy(h => h.Order).Take(20))
        {
            var m = h.M;
            foreach (var thr in new[] { 8.0, 5, 4, 3, MaxErrorMeters })
            {
                var near = Nearest(m, A, B, ia, Ok);
                var idx = near.Where(n => n.Err < thr).ToList();
                if (idx.Count < 4) break;
                if (idx.Count >= 6 && LeastSquaresAffine(idx.Select(n => A[n.I]).ToList(), idx.Select(n => B[n.J]).ToList()) is { } refined) m = refined;
            }
            var good = new List<(int, int, double)>();
            var used = new HashSet<int>();
            foreach (var n in Nearest(m, A, B, ia, Ok).Where(n => n.Err < MaxErrorMeters).OrderBy(n => n.Err))
                if (used.Add(n.J)) good.Add((n.I, n.J, n.Err));
            if (best == null || good.Count > best.Value.Good.Count) best = new Fit(m, good, h.Refl);
        }
        return best is { } b && b.Good.Count >= minInliers ? b : null;
    }

    /// <summary>Transform as [a, b, c, d, e, f]: px = a·x + b·z + c, py = d·x + e·z + f.</summary>
    internal static double[]? Similarity((double X, double Z) a1, (double X, double Z) a2, (double X, double Y) b1, (double X, double Y) b2, int refl)
    {
        double ax = a2.X - a1.X, az = refl * (a2.Z - a1.Z);
        double bx = b2.X - b1.X, by = b2.Y - b1.Y;
        double den = ax * ax + az * az;
        if (den < 1e-9) return null;
        // k = (bx + i·by) / (ax + i·az)
        double kr = (bx * ax + by * az) / den, ki = (by * ax - bx * az) / den;
        double a = kr, b = -ki * refl, d = ki, e = kr * refl;
        double c = b1.X - (a * a1.X + b * a1.Z), f = b1.Y - (d * a1.X + e * a1.Z);
        return new[] { a, b, c, d, e, f };
    }

    internal static (double X, double Y) Apply(double[] m, (double X, double Z) p) => (m[0] * p.X + m[1] * p.Z + m[2], m[3] * p.X + m[4] * p.Z + m[5]);

    /// <summary>Pixels per metre of the transform (square root of the determinant).</summary>
    internal static double Scale(double[] m) => Math.Sqrt(Math.Abs(m[0] * m[4] - m[1] * m[3]));

    private static int Inliers(double[] m, (double X, double Z)[] A, (double X, double Y)[] B, List<int> ia, Func<int, int, bool> ok, double meters)
    {
        double s = Scale(m);
        if (s < 1e-9) return 0;
        int n = 0;
        foreach (var i in ia)
        {
            var p = Apply(m, A[i]);
            for (int j = 0; j < B.Length; j++)
                if (ok(i, j) && Dist(p, B[j]) / s < meters) { n++; break; }
        }
        return n;
    }

    private static List<(int I, int J, double Err)> Nearest(double[] m, (double X, double Z)[] A, (double X, double Y)[] B, List<int> ia, Func<int, int, bool> ok)
    {
        double s = Scale(m);
        var list = new List<(int, int, double)>();
        if (s < 1e-9) return list;
        foreach (var i in ia)
        {
            var p = Apply(m, A[i]);
            int bj = -1; double bd = double.MaxValue;
            for (int j = 0; j < B.Length; j++)
            {
                if (!ok(i, j)) continue;
                double d = Dist(p, B[j]);
                if (d < bd) { bd = d; bj = j; }
            }
            if (bj >= 0) list.Add((i, bj, bd / s));
        }
        return list;
    }

    internal static double[]? LeastSquaresAffine(List<(double X, double Z)> a, List<(double X, double Y)> b)
    {
        // normal equations for [x z 1] · p = target, solved for both outputs
        double sxx = 0, sxz = 0, sx = 0, szz = 0, sz = 0, n = a.Count;
        double tx0 = 0, tx1 = 0, tx2 = 0, ty0 = 0, ty1 = 0, ty2 = 0;
        for (int k = 0; k < a.Count; k++)
        {
            var (x, z) = a[k]; var (u, v) = b[k];
            sxx += x * x; sxz += x * z; sx += x; szz += z * z; sz += z;
            tx0 += x * u; tx1 += z * u; tx2 += u;
            ty0 += x * v; ty1 += z * v; ty2 += v;
        }
        var M = new[,] { { sxx, sxz, sx }, { sxz, szz, sz }, { sx, sz, n } };
        var px = Solve3(M, tx0, tx1, tx2);
        var py = Solve3(M, ty0, ty1, ty2);
        if (px == null || py == null) return null;
        return new[] { px[0], px[1], px[2], py[0], py[1], py[2] };
    }

    private static double[]? Solve3(double[,] m, double r0, double r1, double r2)
    {
        double det = Det(m[0, 0], m[0, 1], m[0, 2], m[1, 0], m[1, 1], m[1, 2], m[2, 0], m[2, 1], m[2, 2]);
        if (Math.Abs(det) < 1e-9) return null;
        double x = Det(r0, m[0, 1], m[0, 2], r1, m[1, 1], m[1, 2], r2, m[2, 1], m[2, 2]) / det;
        double y = Det(m[0, 0], r0, m[0, 2], m[1, 0], r1, m[1, 2], m[2, 0], r2, m[2, 2]) / det;
        double z = Det(m[0, 0], m[0, 1], r0, m[1, 0], m[1, 1], r1, m[2, 0], m[2, 1], r2) / det;
        return new[] { x, y, z };
    }

    private static double Det(double a, double b, double c, double d, double e, double f, double g, double h, double i) =>
        a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);

    private static double Dist((double, double) p, (double, double) q) => Math.Sqrt((p.Item1 - q.Item1) * (p.Item1 - q.Item1) + (p.Item2 - q.Item2) * (p.Item2 - q.Item2));

    private static void Shuffle<T>(List<T> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
