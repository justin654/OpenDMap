using System.Collections.Concurrent;

namespace OpenDMap.Editing;

/// <summary>
/// One stroke of the brush. A <paramref name="source"/> of -1 is the original. <paramref name="soft"/> and <paramref name="strength"/> in
/// percent. With <paramref name="corners"/> it sets corners of a blended ground, with <paramref name="squares"/> it paints whole squares
/// without a soft edge.
/// </summary>
/// <remarks>Going over a place twice doesn't add up: a mask for each tile keeps the strongest cover so far, and every answer is made from
/// the paint before the stroke.</remarks>
public sealed class PaintStroke(GroundPaint before, GroundPixels pixels, int source, double widthPixels, int soft, int strength,
    bool corners, bool squares = false)
{
    private const int Size = PaintPlane.Size;

    /// <summary>Up and down count double: the brush is twice as wide as high, as the ground is seen from the side.</summary>
    private const int Flat = MapGeometry.CellWidth / MapGeometry.CellHeight;

    private sealed class Mask
    {
        public readonly byte[] Cover = new byte[PaintPlane.Count];
        /// <summary>It can't grow any more.</summary>
        public bool Full;
    }

    private readonly double radius = widthPixels / 2, core = widthPixels / 2 * (1 - Math.Clamp(soft, 0, 100) / 100.0);
    private readonly int most = TileEdits.MostOf(strength);
    private readonly bool onCorners = corners && CornerPaint.Takes(before, source);
    private readonly ConcurrentDictionary<(int, int), Mask> masks = new();
    private readonly HashSet<int> set = [];
    private readonly (GroundPaint Paint, int Own) original = source < 0 ? PaintEdits.WithOriginal(before) : (before, -1);
    private GroundPaint? now;
    private (double X, double Y)? last;

    /// <summary>From 0 at 0 to 1 at 1, slowly at both ends.</summary>
    internal static double Smooth(double t)
    {
        if (t >= 1)
            return 1;
        return t <= 0 ? 0 : t * t * (3 - 2 * t);
    }

    /// <summary>To this ground pixel; the first call is the press. Gives the whole paint as it is now.</summary>
    public GroundPaint To(double x, double y)
    {
        var from = last ?? (x, y);
        last = (x, y);
        return Segment(from, (x, y));
    }

    /// <summary>Paints one explicit segment without altering <see cref="last"/>, allowing mirrored multi-cursor strokes on one mask.</summary>
    public GroundPaint Segment((double X, double Y) from, (double X, double Y) to)
    {
        var (x, y) = to;
        if (onCorners)
        {
            var corners = CornerPaint.Under(pixels.Base, from, x, y, widthPixels).Select(c => c.X + c.Y * before.CornerColumns);
            return now = CornerPaint.Paint(before, now ?? before, corners, set, source);
        }
        var box = BoxOf(from, (x, y));
        // a long line leaves most tiles of its box alone
        double reach = Math.Sqrt(Size * Size / 4.0 * (1 + Flat * Flat)) + radius; // the middles of its squares are in the tile too
        var next = PaintTiles.Change(now ?? original.Paint, box, (column, row, tile) =>
        {
            if (Away((column + 0.5) * Size, (row + 0.5) * Size, from, (x, y)) > reach)
                return tile;
            var mask = masks.GetOrAdd((column, row), _ => new());
            bool grown = Grow(mask, PaintTiles.Part(before.Under, box, column, row), column * Size, row * Size, from, (x, y));
            return grown ? Painted(mask, column, row) : tile;
        }, default);
        if (ReferenceEquals(next, original.Paint))
            return before;
        return now = next;
    }

    private PixelRect BoxOf((double X, double Y) from, (double X, double Y) to)
    {
        double over = squares ? GroundColours.Square : 0;
        double left = Math.Min(from.X, to.X) - radius - over, right = Math.Max(from.X, to.X) + radius + over;
        double top = Math.Min(from.Y, to.Y) - radius / Flat - over, bottom = Math.Max(from.Y, to.Y) + radius / Flat + over;
        return new((int)Math.Floor(Math.Max(-1, left)), (int)Math.Floor(Math.Max(-1, top)),
            (int)Math.Ceiling(Math.Clamp(right, 0, before.Columns * Size)), (int)Math.Ceiling(Math.Clamp(bottom, 0, before.Rows * Size)));
    }

    private PaintTile? Painted(Mask mask, int column, int row)
    {
        var tile = before.Tile(column, row);
        if (source < 0)
            return TileEdits.Put(tile, original.Own >= 0 && CornerPaint.Any(before, column, row) ? original.Own : -1, mask.Cover);
        using var cover = new RentedBytes(PaintPlane.Count);
        mask.Cover.CopyTo(cover.Span);
        pixels.Limit(before.Sources[source], column, row, cover.Span);
        return TileEdits.Put(tile, source, cover.Span);
    }

    /// <summary>The square of this pixel has its middle under the brush.</summary>
    private static bool Takes(double x, double y, (double X, double Y) from, (double X, double Y) to, double radius) =>
        Away(GroundColours.MiddleOf(x), GroundColours.MiddleOf(y), from, to) <= radius;

    /// <summary>What a click there paints, from top to bottom.</summary>
    internal static IEnumerable<SquareRow> SquaresUnder(double x, double y, double widthPixels)
    {
        const int side = GroundColours.Square;
        double radius = widthPixels / 2;
        int first = (int)Math.Floor((x - radius) / side) * side, last = (int)Math.Ceiling((x + radius) / side) * side;
        for (int top = (int)Math.Floor((y - radius / Flat) / side) * side; top < y + radius / Flat; top += side)
        {
            int left = first, right = last;
            while (left < right && !Takes(left, top, (x, y), (x, y), radius))
                left += side;
            while (right > left && !Takes(right - side, top, (x, y), (x, y), radius))
                right -= side;
            if (left < right)
                yield return new(left, top, right);
        }
    }

    /// <summary>How far a pixel is from the line, up and down counted double.</summary>
    internal static double Away(double x, double y, (double X, double Y) from, (double X, double Y) to)
    {
        double wide = to.X - from.X, high = (to.Y - from.Y) * Flat, length = wide * wide + high * high;
        x -= from.X;
        y = (y - from.Y) * Flat;
        double along = length == 0 ? 0 : Math.Clamp((x * wide + y * high) / length, 0, 1);
        x -= along * wide;
        y -= along * high;
        return Math.Sqrt(x * x + y * y);
    }

    /// <param name="part">Where in the tile something can change.</param>
    private bool Grow(Mask mask, PixelRect part, int left, int top, (double X, double Y) from, (double X, double Y) to)
    {
        if (mask.Full)
            return false;
        bool grown = false;
        // where all four ends are full everything between them is
        bool same = Cover(part.Left, part.Top) == most && Cover(part.Right - 1, part.Top) == most
            && Cover(part.Left, part.Bottom - 1) == most && Cover(part.Right - 1, part.Bottom - 1) == most;
        for (int y = part.Top; y < part.Bottom; y++)
        {
            var line = mask.Cover.AsSpan(y * Size, Size);
            for (int x = part.Left; x < part.Right; x++)
            {
                if (line[x] >= most)
                    continue;
                int cover = same ? most : Cover(x, y);
                if (cover > line[x])
                {
                    line[x] = (byte)cover;
                    grown = true;
                }
            }
        }
        mask.Full = !mask.Cover.AsSpan().ContainsAnyExcept((byte)most);
        return grown;

        // at least a pixel is soft, or the rim would be jagged
        int Cover(int x, int y) => squares
            ? Takes(left + x, top + y, from, to, radius) ? most : 0
            : (int)(Smooth((radius - Away(left + x + 0.5, top + y + 0.5, from, to)) / Math.Max(1, radius - core)) * most + 0.5);
    }
}
