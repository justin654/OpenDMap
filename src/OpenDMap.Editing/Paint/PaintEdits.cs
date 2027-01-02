namespace OpenDMap.Editing;

/// <summary>
/// Changes of paint: from one to a new one, or the same one if nothing changes. The shares of a pixel, with the original's, are always 255
/// together.
/// </summary>
public static class PaintEdits
{
    private const int Count = PaintPlane.Count, Size = PaintPlane.Size;

    /// <summary>An equal source that is there already is taken.</summary>
    public static (GroundPaint Paint, int Source) With(GroundPaint paint, PaintSource source)
    {
        int there = paint.Sources.IndexOf(source);
        return there >= 0 ? (paint, there) : (paint with { Sources = paint.Sources.Add(source) }, paint.Sources.Length);
    }

    /// <summary>
    /// If the paint over painted corners were only taken away, the corners would show, so the map's own ground is painted over them. Its
    /// number is -1 if no corner is painted.
    /// </summary>
    internal static (GroundPaint Paint, int Own) WithOriginal(GroundPaint paint) =>
        paint.HasCorners ? With(paint, OwnGround(paint.Under)) : (paint, -1);

    internal static PaintSource OwnGround(GroundStamp under) => new(PaintKind.Ground, [under.Path], Width: under.PieceSize);

    /// <summary>The picture over its rectangle. Clear parts of it become holes. Slow; for a background thread.</summary>
    public static GroundPaint WholeGround(GroundPaint paint, PaintSource picture, GroundPixels pixels, IProgress<double>? progress,
        CancellationToken stop)
    {
        var (with, source) = With(paint, picture);
        (with, int hole) = With(with, PaintSource.Hole);
        var next = PaintTiles.Change(with, picture.Place, (column, row, tile) =>
        {
            byte[] alpha = new byte[Count], clear = new byte[Count];
            var part = PaintTiles.Part(with.Under, picture.Place, column, row);
            using var rented = new RentedBytes(part.Width * part.Height);
            var seen = rented.Span;
            pixels.Alpha(picture, column * Size + part.Left, row * Size + part.Top, part.Width, part.Height, seen);
            for (int y = 0; y < part.Height; y++)
                for (int x = 0; x < part.Width; x++)
                {
                    byte strength = seen[y * part.Width + x];
                    int at = (part.Top + y) * Size + part.Left + x;
                    alpha[at] = strength;
                    clear[at] = (byte)(255 - strength);
                }
            return clear.AsSpan().ContainsAnyExcept((byte)0) ? TileEdits.Put(tile, [(source, alpha), (hole, clear)])
                : TileEdits.Put(tile, source, alpha);
        }, stop, progress);
        return ReferenceEquals(next, with) ? paint : next;
    }

    /// <summary>
    /// The source over these cells, a diamond on the screen; its soft edge goes inwards. The rest as in <see cref="PaintStroke"/>. Slow if
    /// large; for a background thread.
    /// </summary>
    public static GroundPaint Area(GroundPaint paint, GroundPixels pixels, MapGeometry places, CellRect area, int source, int soft,
        int strength, bool corners, CancellationToken stop, bool squares = false, int rimSource = -1, int rimCells = 0,
        bool hardOuter = false)
    {
        int wide = area.Right - area.Left + 1, high = area.Bottom - area.Top + 1;
        if (wide < 1 || high < 1)
            return paint;
        var box = GroundPick.PlaceOf(places, area.Left, area.Top, wide, high, (wide + high) * MapGeometry.CellWidth / 2,
            (wide + high) * MapGeometry.CellHeight / 2).RelativeTo(pixels.Base.Place);
        if (corners && CornerPaint.Takes(paint, source))
            return CornerPaint.Paint(paint, paint, CornerPaint.Inside(paint, box, SoftShape.Cells(box, wide, high, 0, 100)), [], source);

        bool hasRim = rimSource >= 0 && rimSource != source && rimCells > 0;
        if (hasRim)
        {
            var outerArea = new CellRect(area.Left - rimCells, area.Top - rimCells, area.Right + rimCells, area.Bottom + rimCells);
            int outW = outerArea.Right - outerArea.Left + 1, outH = outerArea.Bottom - outerArea.Top + 1;
            var outerBox = GroundPick.PlaceOf(places, outerArea.Left, outerArea.Top, outW, outH,
                (outW + outH) * MapGeometry.CellWidth / 2, (outW + outH) * MapGeometry.CellHeight / 2).RelativeTo(pixels.Base.Place);
            var innerShape = SoftShape.Cells(box, wide, high, soft, strength, squares);
            var outerShape = SoftShape.Cells(outerBox, outW, outH, hardOuter ? 0 : soft, strength, squares);
            if (squares)
                outerBox = new(outerBox.Left - GroundColours.Square, outerBox.Top - GroundColours.Square,
                    outerBox.Right + GroundColours.Square, outerBox.Bottom + GroundColours.Square);
            var (withRimPaint, ownRim) = source < 0 ? WithOriginal(paint) : (paint, -1);
            var rimResult = PaintTiles.Change(withRimPaint, outerBox, (column, row, tile) =>
            {
                using var innerCov = new RentedBytes(Count);
                using var outerCov = new RentedBytes(Count);
                innerShape.Cover(withRimPaint.Under, column, row, innerCov.Span);
                outerShape.Cover(withRimPaint.Under, column, row, outerCov.Span);
                for (int i = 0; i < Count; i++)
                    if (outerCov.Span[i] < innerCov.Span[i])
                        outerCov.Span[i] = innerCov.Span[i];
                if (source >= 0)
                    pixels.Limit(withRimPaint.Sources[source], column, row, innerCov.Span);
                pixels.Limit(withRimPaint.Sources[rimSource], column, row, outerCov.Span);
                int innerId = ownRim >= 0 && CornerPaint.Any(withRimPaint, column, row) ? ownRim : source;
                return TileEdits.PutWithRim(tile, innerId, innerCov.Span, rimSource, outerCov.Span);
            }, stop);
            return ReferenceEquals(rimResult, withRimPaint) ? paint : rimResult;
        }

        var shape = SoftShape.Cells(box, wide, high, hardOuter ? 0 : soft, strength, squares);
        if (squares)
            box = new(box.Left - GroundColours.Square, box.Top - GroundColours.Square, box.Right + GroundColours.Square,
                box.Bottom + GroundColours.Square);
        var (with, own) = source < 0 ? WithOriginal(paint) : (paint, -1);
        var next = PaintTiles.Change(with, box, (column, row, tile) =>
        {
            using var cover = new RentedBytes(Count);
            shape.Cover(with.Under, column, row, cover.Span);
            if (source >= 0)
                pixels.Limit(with.Sources[source], column, row, cover.Span);
            return TileEdits.Put(tile, own >= 0 && CornerPaint.Any(with, column, row) ? own : source, cover.Span);
        }, stop);
        return ReferenceEquals(next, with) ? paint : next;
    }

    /// <summary>Paint that is empty becomes null.</summary>
    public static MapState SetPaint(MapState s, GroundPaint paint)
    {
        var next = paint.IsEmpty ? null : paint;
        return ReferenceEquals(next, s.Paint) ? s : s with { Paint = next };
    }

    /// <summary>Whether <paramref name="texture"/> is currently painted on <paramref name="paint"/> with Stochastic enabled, or null if absent.</summary>
    public static bool? StochasticOnMap(GroundPaint? paint, PaintSource? texture)
    {
        if (paint is null || texture is not { CanStochastic: true })
            return null;
        var baseTex = texture.WithStochastic(false);
        bool anyStoch = false, anyPlain = false;
        for (int i = 0; i < paint.Sources.Length; i++)
        {
            var src = paint.Sources[i];
            if (!src.CanStochastic || !src.WithStochastic(false).Equals(baseTex) || !IsSourceUsed(paint, i))
                continue;
            if (src.Stochastic) anyStoch = true;
            else anyPlain = true;
        }
        return anyStoch ? true : anyPlain ? false : null;
    }

    /// <summary>Converts all painted strokes and corners of <paramref name="texture"/> on <paramref name="paint"/> to or from stochastic tiling.</summary>
    public static GroundPaint WithStochastic(GroundPaint paint, PaintSource texture, bool stochastic)
    {
        if (!texture.CanStochastic)
            return paint;
        var baseTex = texture.WithStochastic(false);
        var current = paint;
        foreach (var src in paint.Sources)
            if (src.CanStochastic && src.Stochastic != stochastic && src.WithStochastic(false).Equals(baseTex))
                current = ReplaceSource(current, src, src.WithStochastic(stochastic));
        return current;
    }

    private static bool IsSourceUsed(GroundPaint paint, int source)
    {
        ushort cornerCode = (ushort)(GroundPaint.FirstSource + source);
        return paint.Tiles.Distinct().Any(row => row.Any(t => t?.Parts.Any(p => p.Source == source) == true))
            || paint.Corners.Distinct().Any(row => row.Contains(cornerCode));
    }

    private static GroundPaint ReplaceSource(GroundPaint paint, PaintSource from, PaintSource to)
    {
        int old = paint.Sources.IndexOf(from);
        if (old < 0 || from.Equals(to))
            return paint;
        int there = paint.Sources.IndexOf(to);
        if (there < 0)
            return paint with { Sources = paint.Sources.SetItem(old, to) };
        byte[] all = new byte[Count];
        Array.Fill(all, (byte)255);
        var next = PaintTiles.Change(paint, PaintTiles.Everywhere,
            (_, _, tile) => tile?.Parts.Any(p => p.Source == old) == true ? TileEdits.Replace(tile, old, there, all) : tile, default);
        if (!next.HasCorners)
            return next;
        ushort oldCorner = (ushort)(GroundPaint.FirstSource + old), newCorner = (ushort)(GroundPaint.FirstSource + there);
        var rows = next.Corners.Select(row => row.IsEmpty || !row.Contains(oldCorner)
            ? row : [.. row.Select(c => c == oldCorner ? newCorner : c)]).ToArray();
        return next with { Corners = [.. rows] };
    }
}
