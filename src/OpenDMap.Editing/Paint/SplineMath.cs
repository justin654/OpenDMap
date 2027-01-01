using System.Collections.Immutable;
using OpenDMap.Formats;
using Point = (double X, double Y);

namespace OpenDMap.Editing;

/// <summary>
/// Centripetal Catmull-Rom curves (alpha = 0.5, free of cusps and loops) for roads, trails and rivers, and the cells beside them where
/// bank props go.
/// </summary>
public static class SplineMath
{
    /// <summary>A smooth curve through every node, a point about every <paramref name="stepPixels"/>.</summary>
    public static ImmutableArray<Point> Evaluate(IReadOnlyList<Point> nodes, double stepPixels = 6.0, bool closed = false)
    {
        int n = nodes.Count;
        double step = Math.Max(1.5, stepPixels);
        if (n < 2)
            return [.. nodes];
        if (n == 2 && !closed)
            return Line(nodes[0], nodes[1], step);
        var curve = ImmutableArray.CreateBuilder<Point>();
        for (int i = 0; i < (closed ? n : n - 1); i++)
        {
            var (p0, p1, p2, p3) = closed
                ? (nodes[(i - 1 + n) % n], nodes[i], nodes[(i + 1) % n], nodes[(i + 2) % n])
                : (i == 0 ? Beyond(nodes[0], nodes[1]) : nodes[i - 1], nodes[i], nodes[i + 1], i + 2 >= n ? Beyond(nodes[i + 1], nodes[i]) : nodes[i + 2]);
            Span(curve, p0, p1, p2, p3, step, first: i == 0);
        }
        return curve.ToImmutable();
    }

    /// <summary>
    /// Cells on both sides outside a corridor <paramref name="corridorDiameterCells"/> wide along a curve in world pixels, about
    /// <paramref name="spacingCells"/> apart and never inside another bend of it.
    /// </summary>
    public static ImmutableArray<(int CellX, int CellY)> SampleBankCells(IReadOnlyList<Point> worldCurve, MapGeometry places,
        double corridorDiameterCells, int spacingCells = 4, double bankMarginCells = 1.15)
    {
        int spacing = Math.Max(1, spacingCells);
        double offset = Math.Max(0.75, corridorDiameterCells * 0.5 + bankMarginCells);
        double exclude = Math.Max(0.5, corridorDiameterCells * 0.5 + 0.35);
        // in cell units, where the 2:1 diamonds are squares and distances are true
        var iso = worldCurve.Select(p => (U: p.X / MapGeometry.CellWidth, V: p.Y / MapGeometry.CellHeight)).ToArray();
        var chosen = new List<(int CellX, int CellY)>();
        double carried = spacing * 0.5;
        for (int i = 0; i < iso.Length - 1; i++)
        {
            double du = iso[i + 1].U - iso[i].U, dv = iso[i + 1].V - iso[i].V, length = Hypot(du, dv);
            if (length < 1e-4)
                continue;
            var (tu, tv) = (du / length, dv / length);
            double walked = 0.0;
            while (walked + (spacing - carried) <= length)
            {
                walked += spacing - carried;
                carried = 0.0;
                double u = iso[i].U + tu * walked, v = iso[i].V + tv * walked;
                Consider(u - tv * offset, v + tu * offset);
                Consider(u + tv * offset, v - tu * offset);
            }
            carried += length - walked;
        }
        return [.. chosen];

        void Consider(double u, double v)
        {
            var (cx, cy) = places.CellAt(u * MapGeometry.CellWidth, v * MapGeometry.CellHeight);
            var (mx, my) = places.CellMiddle(cx, cy);
            double cu = mx / MapGeometry.CellWidth, cv = my / MapGeometry.CellHeight; // whole units, as props have always been placed
            bool free = places.Contains(cx, cy)
                && !iso.Where((_, k) => k % 2 == 0).Any(p => Hypot(cu - p.U, cv - p.V) < exclude)
                && !chosen.Exists(c => (cx - c.CellX) * (double)(cx - c.CellX) + (cy - c.CellY) * (double)(cy - c.CellY) < spacing * (double)spacing * 0.72);
            if (free)
                chosen.Add((cx, cy));
        }
    }

    private static ImmutableArray<Point> Line(Point a, Point b, double step)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(Hypot(b.X - a.X, b.Y - a.Y) / step));
        return [.. Enumerable.Range(0, steps + 1).Select(s => Lerp(a, b, (double)s / steps))];
    }

    /// <summary>The curve from <paramref name="p1"/> to <paramref name="p2"/>, with its first point only on the first span.</summary>
    private static void Span(ImmutableArray<Point>.Builder curve, Point p0, Point p1, Point p2, Point p3, double step, bool first)
    {
        double chord = Hypot(p2.X - p1.X, p2.Y - p1.Y);
        if (chord < 0.5)
        {
            if (first)
                curve.Add(p1);
            return;
        }
        // centripetal knots: the square root of the distance apart
        double t1 = Knot(p0, p1), t2 = t1 + Knot(p1, p2), t3 = t2 + Knot(p2, p3);
        int steps = Math.Clamp((int)Math.Ceiling(chord / step), 4, 256);
        for (int s = first ? 0 : 1; s <= steps; s++)
        {
            double t = t1 + (t2 - t1) * s / steps;
            // Barry and Goldman's pyramid, with t0 = 0
            var (a1, a2, a3) = (Lerp(p0, p1, t / t1), Lerp(p1, p2, (t - t1) / (t2 - t1)), Lerp(p2, p3, (t - t2) / (t3 - t2)));
            curve.Add(Lerp(Lerp(a1, a2, t / t2), Lerp(a2, a3, (t - t1) / (t3 - t1)), (t - t1) / (t2 - t1)));
        }
    }

    /// <summary>A node as far beyond <paramref name="end"/> as <paramref name="next"/> is before it, for the open ends.</summary>
    private static Point Beyond(Point end, Point next) => (2 * end.X - next.X, 2 * end.Y - next.Y);

    private static double Knot(Point a, Point b) => Math.Max(1.0, Math.Sqrt(Hypot(b.X - a.X, b.Y - a.Y)));

    private static Point Lerp(Point a, Point b, double u) => (a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u);

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);
}
