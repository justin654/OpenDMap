using OpenDMap.Formats;

namespace OpenDMap.Editing;

[Flags]
public enum StampParts { None = 0, Ground = 1, Cells = 2, Things = 4, All = Ground | Cells | Things }

public static class StampEdits
{
    private const int Count = PaintPlane.Count, Size = PaintPlane.Size;

    /// <summary>
    /// Its files must be in <see cref="MapProject.Files"/> before. Exits are left out. Throws like <see cref="ObjectEdits.Paste"/>.
    /// </summary>
    public static MapState Stamp(MapState s, GroundPixels pixels, GroundPick pick, int cellX, int cellY, int soft, StampParts parts)
    {
        if (parts.HasFlag(StampParts.Ground))
        {
            var paint = OnGround(s.Paint ?? GroundPaint.None(pixels.Base.Stamp), s.Places, pixels, pick, cellX, cellY, soft);
            s = PaintEdits.SetPaint(pick.Own.Aggregate(s, OwnPictures.Add), paint);
        }
        if (parts.HasFlag(StampParts.Cells) && pick.FromMap)
            s = CellEdits.Put(s, cellX, cellY, pick.CellsX, pick.CellsY, pick.Cells);
        return parts.HasFlag(StampParts.Things) && pick.Things.Things.Length > 0
            ? ObjectEdits.Paste(s, pick.Things, cellX, cellY, out _) : s;
    }

    private static GroundPaint OnGround(GroundPaint paint, MapGeometry places, GroundPixels pixels, GroundPick pick, int cellX, int cellY,
        int soft)
    {
        var box = pick.Place(places, cellX, cellY).RelativeTo(pixels.Base.Place);
        var shape = pick.FromMap ? SoftShape.Cells(box, pick.CellsX, pick.CellsY, soft, 100) : SoftShape.Whole(box, soft, 100);
        var (with, sources) = WithSourcesOf(pick, paint, box);
        int own = with.Sources.IndexOf(PaintEdits.OwnGround(paint.Under));
        var next = PaintTiles.Change(with, box, (column, row, tile) =>
        {
            using var mask = new RentedBytes(Count);
            shape.Cover(with.Under, column, row, mask.Span);
            if (!mask.Span.ContainsAnyExcept((byte)0))
                return tile;
            var covers = CoversOf(pick, with, sources, box, pixels, column, row, mask.Span);
            // the map's own ground at its own place is the original
            int original = covers.FindIndex(c => c.Source == own);
            if (original >= 0 && !CornerPaint.Any(with, column, row))
                covers[original] = (-1, covers[original].Cover);
            return TileEdits.Put(tile, covers);
        }, default);
        return ReferenceEquals(next, with) ? paint : next;
    }

    private static (GroundPaint Paint, List<int> Numbers) WithSourcesOf(GroundPick pick, GroundPaint paint, PixelRect box)
    {
        var numbers = new List<int>();
        foreach (var source in pick.Sources)
        {
            (paint, int number) = PaintEdits.With(paint, source.Moved(box.Left, box.Top));
            numbers.Add(number);
        }
        return (paint, numbers);
    }

    /// <summary>What a pick lays over one tile of the map, by its sources there.</summary>
    /// <param name="paint">With the pick's sources, whose numbers in it are <paramref name="sources"/>.</param>
    /// <param name="mask">How strongly the pick covers each pixel of the tile.</param>
    private static List<(int Source, byte[] Cover)> CoversOf(GroundPick pick, GroundPaint paint, List<int> sources, PixelRect box,
        GroundPixels pixels, int column, int row, ReadOnlySpan<byte> mask)
    {
        using var rentedWeight = new RentedBytes(Count);
        using var rentedSum = new RentedBytes(Count);
        Span<byte> weight = rentedWeight.Span, sum = rentedSum.Span;
        sum.Clear();
        var covers = new List<(int Source, byte[] Cover)>();
        var part = PaintTiles.Part(paint.Under, box, column, row);
        foreach (var (x, y, painted) in pick.Tiles)
        {
            int left = box.Left + x - column * Size, top = box.Top + y - row * Size;
            PixelRect both = new(Math.Max(part.Left, left), Math.Max(part.Top, top), Math.Min(part.Right, left + Size),
                Math.Min(part.Bottom, top + Size));
            if (both.Width <= 0 || both.Height <= 0)
                continue;
            foreach (var (source, plane) in painted.Parts)
            {
                plane.Read(weight);
                AddShare(CoverOf(sources[source]), weight, left, top, both, sum, mask);
            }
        }
        // the first source has what the others leave
        weight.Fill(255);
        TileBytes.Subtract(weight, sum);
        var first = paint.Sources[sources[0]];
        if (first.Kind == PaintKind.Picture)
            pixels.Limit(first, column, row, weight);
        AddShare(CoverOf(sources[0]), weight, 0, 0, part, sum, mask);
        return covers;

        byte[] CoverOf(int source)
        {
            if (covers.Find(c => c.Source == source).Cover is { } there)
                return there;
            byte[] added = new byte[Count];
            covers.Add((source, added));
            return added;
        }
    }

    /// <summary>
    /// As much of the weight as the mask lets through. It begins at <paramref name="left"/>, <paramref name="top"/> in the tile.
    /// <paramref name="sum"/> is all weights so far.
    /// </summary>
    private static void AddShare(Span<byte> cover, ReadOnlySpan<byte> weight, int left, int top, PixelRect where, Span<byte> sum,
        ReadOnlySpan<byte> mask)
    {
        for (int y = where.Top; y < where.Bottom; y++)
            for (int x = where.Left; x < where.Right; x++)
            {
                // rounded together, or many small parts could be more than the whole
                int at = y * Size + x, before = sum[at], now = before + weight[(y - top) * Size + x - left];
                sum[at] = (byte)now;
                cover[at] = (byte)((now * mask[at] + 127) / 255 - (before * mask[at] + 127) / 255);
            }
    }
}
