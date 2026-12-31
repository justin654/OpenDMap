namespace OpenDMap.Editing;

/// <summary>Live mirror / rotational symmetry modes for building balanced PvP arenas, CTF, and Guild War maps.</summary>
public enum SymmetryMode
{
    Off,
    MirrorX,    // Mirrors cell X -> (Width - 1 - X)
    MirrorY,    // Mirrors cell Y -> (Height - 1 - Y)
    FourWay,    // 4-quadrant mirror across both X and Y axes
    Rotational, // 180-degree point symmetry (X -> Width - 1 - X, Y -> Height - 1 - Y)
}

public static class Symmetry
{
    public static string Label(SymmetryMode mode) => mode switch
    {
        SymmetryMode.MirrorX => "Mirror X",
        SymmetryMode.MirrorY => "Mirror Y",
        SymmetryMode.FourWay => "4-Way",
        SymmetryMode.Rotational => "180°",
        _ => "Symmetry",
    };

    /// <summary>Returns the primary cell followed by any distinct mirrored copies inside <paramref name="places"/>.</summary>
    public static IReadOnlyList<(int X, int Y)> Cells(SymmetryMode mode, MapGeometry places, int x, int y, bool clampInside = false)
    {
        if (mode == SymmetryMode.Off)
            return [(x, y)];

        int mx = places.Width - 1 - x;
        int my = places.Height - 1 - y;
        Span<(int X, int Y)> raw = mode switch
        {
            SymmetryMode.MirrorX => [(x, y), (mx, y)],
            SymmetryMode.MirrorY => [(x, y), (x, my)],
            SymmetryMode.Rotational => [(x, y), (mx, my)],
            SymmetryMode.FourWay => [(x, y), (mx, y), (x, my), (mx, my)],
            _ => [(x, y)],
        };

        var result = new List<(int X, int Y)>(raw.Length);
        foreach (var pt in raw)
        {
            if (clampInside && !places.Contains(pt.X, pt.Y))
                continue;
            if (!result.Contains(pt))
                result.Add(pt);
        }
        return result;
    }

    public static IEnumerable<(int X, int Y)> ExpandCells(SymmetryMode mode, MapGeometry places, IEnumerable<(int X, int Y)> cells)
    {
        if (mode == SymmetryMode.Off)
            return cells;
        var seen = new HashSet<(int X, int Y)>();
        var list = new List<(int X, int Y)>();
        foreach (var (x, y) in cells)
            foreach (var m in Cells(mode, places, x, y, clampInside: true))
                if (seen.Add(m))
                    list.Add(m);
        return list;
    }

    public static IReadOnlyList<CellRect> Areas(SymmetryMode mode, MapGeometry places, CellRect area)
    {
        if (mode == SymmetryMode.Off)
            return [area];

        int w = places.Width, h = places.Height;
        CellRect FlipX(CellRect r) => Norm(w - 1 - r.Right, r.Top, w - 1 - r.Left, r.Bottom);
        CellRect FlipY(CellRect r) => Norm(r.Left, h - 1 - r.Bottom, r.Right, h - 1 - r.Top);

        CellRect baseNorm = Norm(area.Left, area.Top, area.Right, area.Bottom);
        CellRect[] candidates = mode switch
        {
            SymmetryMode.MirrorX => [baseNorm, FlipX(baseNorm)],
            SymmetryMode.MirrorY => [baseNorm, FlipY(baseNorm)],
            SymmetryMode.Rotational => [baseNorm, FlipY(FlipX(baseNorm))],
            SymmetryMode.FourWay => [baseNorm, FlipX(baseNorm), FlipY(baseNorm), FlipY(FlipX(baseNorm))],
            _ => [baseNorm],
        };
        return [.. candidates.Distinct()];

        static CellRect Norm(int l, int t, int r, int b) =>
            new(Math.Min(l, r), Math.Min(t, b), Math.Max(l, r), Math.Max(t, b));
    }

    public static IReadOnlyList<((int X, int Y) From, (int X, int Y) To)> Lines(
        SymmetryMode mode,
        MapGeometry places,
        (int X, int Y) from,
        (int X, int Y) to)
    {
        if (mode == SymmetryMode.Off)
            return [(from, to)];
        var froms = RawTransforms(mode, places, from.X, from.Y);
        var tos = RawTransforms(mode, places, to.X, to.Y);
        var list = new List<((int X, int Y), (int X, int Y))>(froms.Length);
        for (int i = 0; i < froms.Length; i++)
        {
            var seg = (froms[i], tos[i]);
            if (!list.Contains(seg))
                list.Add(seg);
        }
        return list;
    }

    public static IReadOnlyList<IReadOnlyList<(int X, int Y)>> Paths(
        SymmetryMode mode,
        MapGeometry places,
        IReadOnlyList<(int X, int Y)> points)
    {
        if (mode == SymmetryMode.Off || points.Count == 0)
            return [points];
        int copies = mode == SymmetryMode.FourWay ? 4 : 2;
        var paths = new List<IReadOnlyList<(int X, int Y)>>(copies);
        for (int k = 0; k < copies; k++)
        {
            var transformed = new (int X, int Y)[points.Count];
            for (int i = 0; i < points.Count; i++)
                transformed[i] = TransformIndex(mode, places, points[i].X, points[i].Y, k);
            paths.Add(transformed);
        }
        return paths;
    }

    /// <summary>Transforms a map-world pixel coordinate (continuous double) into all active symmetry copies (fixed arity per mode).</summary>
    public static (double X, double Y)[] WorldPixels(SymmetryMode mode, MapGeometry places, double worldX, double worldY)
    {
        if (mode == SymmetryMode.Off)
            return [(worldX, worldY)];

        // Convert continuous world pixel to continuous cell coordinates (cx, cy)
        double across = (worldX - places.PixelWidth / 2.0) / MapGeometry.CellWidth;
        double down = (worldY - MapGeometry.CellHeight / 2.0) / MapGeometry.CellHeight;
        double cx = down + across;
        double cy = down - across;

        double mx = places.Width - 1.0 - cx;
        double my = places.Height - 1.0 - cy;

        static (double X, double Y) ToWorld(MapGeometry p, double cellX, double cellY) =>
            (p.PixelWidth / 2.0 + (cellX - cellY) * (MapGeometry.CellWidth / 2.0),
             MapGeometry.CellHeight / 2.0 + (cellX + cellY) * (MapGeometry.CellHeight / 2.0));

        return mode switch
        {
            SymmetryMode.MirrorX => [ToWorld(places, cx, cy), ToWorld(places, mx, cy)],
            SymmetryMode.MirrorY => [ToWorld(places, cx, cy), ToWorld(places, cx, my)],
            SymmetryMode.Rotational => [ToWorld(places, cx, cy), ToWorld(places, mx, my)],
            SymmetryMode.FourWay => [ToWorld(places, cx, cy), ToWorld(places, mx, cy), ToWorld(places, cx, my), ToWorld(places, mx, my)],
            _ => [(worldX, worldY)],
        };
    }

    private static (int X, int Y)[] RawTransforms(SymmetryMode mode, MapGeometry places, int x, int y)
    {
        int copies = mode == SymmetryMode.Off ? 1 : mode == SymmetryMode.FourWay ? 4 : 2;
        var res = new (int X, int Y)[copies];
        for (int k = 0; k < copies; k++)
            res[k] = TransformIndex(mode, places, x, y, k);
        return res;
    }

    private static (int X, int Y) TransformIndex(SymmetryMode mode, MapGeometry places, int x, int y, int index)
    {
        int mx = places.Width - 1 - x, my = places.Height - 1 - y;
        return (mode, index) switch
        {
            (_, 0) => (x, y),
            (SymmetryMode.MirrorX, 1) => (mx, y),
            (SymmetryMode.MirrorY, 1) => (x, my),
            (SymmetryMode.Rotational, 1) => (mx, my),
            (SymmetryMode.FourWay, 1) => (mx, y),
            (SymmetryMode.FourWay, 2) => (x, my),
            (SymmetryMode.FourWay, 3) => (mx, my),
            _ => (x, y),
        };
    }
}
