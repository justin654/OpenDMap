using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Evaluates centripetal Catmull-Rom curves (alpha = 0.5, cusp- and loop-free) for curved roads, mountain trails, and rivers,
/// and computes isometric normal offsets for roadside / riverbank prop placement.
/// </summary>
public static class SplineMath
{
    /// <summary>
    /// Samples a smooth centripetal Catmull-Rom curve passing through every control point in <paramref name="nodes"/>,
    /// subdivided approximately every <paramref name="stepPixels"/> pixels.
    /// </summary>
    public static ImmutableArray<(double X, double Y)> Evaluate(
        IReadOnlyList<(double X, double Y)> nodes,
        double stepPixels = 6.0,
        bool closed = false)
    {
        if (nodes.Count == 0)
            return [];
        if (nodes.Count == 1)
            return [nodes[0]];

        stepPixels = Math.Max(1.5, stepPixels);
        if (nodes.Count == 2 && !closed)
        {
            var builder = ImmutableArray.CreateBuilder<(double X, double Y)>();
            AppendLine(builder, nodes[0], nodes[1], stepPixels, includeStart: true);
            return builder.ToImmutable();
        }

        int n = nodes.Count;
        int spanCount = closed ? n : n - 1;
        var result = ImmutableArray.CreateBuilder<(double X, double Y)>(spanCount * 12 + 1);

        for (int i = 0; i < spanCount; i++)
        {
            (double X, double Y) p0, p1, p2, p3;
            if (closed)
            {
                p0 = nodes[(i - 1 + n) % n];
                p1 = nodes[i];
                p2 = nodes[(i + 1) % n];
                p3 = nodes[(i + 2) % n];
            }
            else
            {
                p1 = nodes[i];
                p2 = nodes[i + 1];
                p0 = i == 0 ? (2 * p1.X - p2.X, 2 * p1.Y - p2.Y) : nodes[i - 1];
                p3 = i + 2 >= n ? (2 * p2.X - p1.X, 2 * p2.Y - p1.Y) : nodes[i + 2];
            }

            double chord = Hypot(p2.X - p1.X, p2.Y - p1.Y);
            if (chord < 0.5)
            {
                if (i == 0)
                    result.Add(p1);
                continue;
            }

            // Centripetal knot spacing: dt = distance^0.5 prevents self-intersections and sharp cusps
            double t0 = 0.0;
            double t1 = t0 + Math.Max(1.0, Math.Sqrt(Hypot(p1.X - p0.X, p1.Y - p0.Y)));
            double t2 = t1 + Math.Max(1.0, Math.Sqrt(chord));
            double t3 = t2 + Math.Max(1.0, Math.Sqrt(Hypot(p3.X - p2.X, p3.Y - p2.Y)));

            int steps = Math.Clamp((int)Math.Ceiling(chord / stepPixels), 4, 256);
            int startStep = i == 0 ? 0 : 1;
            for (int s = startStep; s <= steps; s++)
            {
                double t = t1 + (t2 - t1) * s / steps;
                result.Add(BarryGoldman(p0, p1, p2, p3, t0, t1, t2, t3, t));
            }
        }

        return result.ToImmutable();
    }

    /// <summary>
    /// Computes left and right bank cell anchors offset perpendicularly outside an isometric road or river corridor.
    /// Coordinates in <paramref name="worldCurve"/> are in world pixels.
    /// </summary>
    public static ImmutableArray<(int CellX, int CellY)> SampleBankCells(
        IReadOnlyList<(double X, double Y)> worldCurve,
        MapGeometry places,
        double corridorDiameterCells,
        int spacingCells = 4,
        double bankMarginCells = 1.15)
    {
        if (worldCurve.Count < 2)
            return [];

        spacingCells = Math.Max(1, spacingCells);
        double offsetIso = Math.Max(0.75, corridorDiameterCells * 0.5 + bankMarginCells);
        double excludeIso = Math.Max(0.5, corridorDiameterCells * 0.5 + 0.35);
        double minSpacingSq = spacingCells * (double)spacingCells;

        // Convert curve to normalized isometric cell-plane units so 2:1 diamond circles become true Euclidean circles
        var isoCurve = new (double U, double V)[worldCurve.Count];
        for (int i = 0; i < worldCurve.Count; i++)
            isoCurve[i] = (worldCurve[i].X / MapGeometry.CellWidth, worldCurve[i].Y / MapGeometry.CellHeight);

        var chosen = new List<(int X, int Y)>();
        double accumIso = spacingCells * 0.5;

        for (int i = 0; i < isoCurve.Length - 1; i++)
        {
            double du = isoCurve[i + 1].U - isoCurve[i].U;
            double dv = isoCurve[i + 1].V - isoCurve[i].V;
            double segLen = Hypot(du, dv);
            if (segLen < 1e-4)
                continue;

            double tu = du / segLen, tv = dv / segLen;
            // Unit perpendicular in isometric plane
            double nu = -tv, nv = tu;

            double walked = 0.0;
            while (walked < segLen)
            {
                double remain = spacingCells - accumIso;
                if (walked + remain <= segLen)
                {
                    walked += remain;
                    accumIso = 0.0;
                    double cu = isoCurve[i].U + tu * walked;
                    double cv = isoCurve[i].V + tv * walked;

                    TryAddSide(cu + nu * offsetIso, cv + nv * offsetIso);
                    TryAddSide(cu - nu * offsetIso, cv - nv * offsetIso);
                }
                else
                {
                    accumIso += segLen - walked;
                    break;
                }
            }
        }

        return [.. chosen];

        void TryAddSide(double bu, double bv)
        {
            double wx = bu * MapGeometry.CellWidth;
            double wy = bv * MapGeometry.CellHeight;
            var (cx, cy) = places.CellAt(wx, wy);
            if (!places.Contains(cx, cy))
                return;

            // Ensure cell center isn't encroaching into another bend of the spline corridor
            var (cellWx, cellWy) = places.CellMiddle(cx, cy);
            double cellU = cellWx / MapGeometry.CellWidth;
            double cellV = cellWy / MapGeometry.CellHeight;
            for (int k = 0; k < isoCurve.Length; k += 2)
            {
                double d = Hypot(cellU - isoCurve[k].U, cellV - isoCurve[k].V);
                if (d < excludeIso)
                    return;
            }

            foreach (var (ox, oy) in chosen)
            {
                double dx = cx - ox, dy = cy - oy;
                if (dx * dx + dy * dy < minSpacingSq * 0.72)
                    return;
            }

            chosen.Add((cx, cy));
        }
    }

    private static (double X, double Y) BarryGoldman(
        (double X, double Y) p0, (double X, double Y) p1, (double X, double Y) p2, (double X, double Y) p3,
        double t0, double t1, double t2, double t3, double t)
    {
        var a1 = Lerp(p0, p1, (t - t0) / (t1 - t0));
        var a2 = Lerp(p1, p2, (t - t1) / (t2 - t1));
        var a3 = Lerp(p2, p3, (t - t2) / (t3 - t2));

        var b1 = Lerp(a1, a2, (t - t0) / (t2 - t0));
        var b2 = Lerp(a2, a3, (t - t1) / (t3 - t1));

        return Lerp(b1, b2, (t - t1) / (t2 - t1));
    }

    private static (double X, double Y) Lerp((double X, double Y) a, (double X, double Y) b, double u) =>
        (a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u);

    private static void AppendLine(
        ImmutableArray<(double X, double Y)>.Builder to,
        (double X, double Y) a,
        (double X, double Y) b,
        double stepPixels,
        bool includeStart)
    {
        double dist = Hypot(b.X - a.X, b.Y - a.Y);
        int steps = Math.Max(1, (int)Math.Ceiling(dist / stepPixels));
        for (int s = includeStart ? 0 : 1; s <= steps; s++)
            to.Add(Lerp(a, b, (double)s / steps));
    }

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);
}
