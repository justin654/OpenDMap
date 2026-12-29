using System.Collections.Concurrent;

namespace OpenDMap.Editing;

/// <summary>
/// One stroke of the brush. A <paramref name="source"/> of -1 is the original. <paramref name="soft"/> and <paramref name="strength"/> in
/// percent. With <paramref name="corners"/> it sets corners of a blended ground.
/// </summary>
/// <remarks>Going over a place twice doesn't add up: a mask for each tile keeps the strongest cover so far, and every answer is made from
/// the paint before the stroke.</remarks>
public sealed class PaintStroke(GroundPaint before, GroundPixels pixels, int source, double widthPixels, int soft, int strength,
    bool corners)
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
    private readonly int most = (Math.Clamp(strength, 0, 100) * 255 + 50) / 100;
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
        if (onCorners)
        {
            var corners = CornerPaint.Under(pixels.Base, from, x, y, widthPixels).Select(c => c.X + c.Y * before.CornerColumns);
            return now = CornerPaint.Paint(before, now ?? before, corners, set, source);
        }
        var box = BoxOf(from, (x, y));
        // a long line leaves most tiles of its box alone
        double reach = Math.Sqrt(Size * Size / 4.0 * (1 + Flat * Flat)) + radius;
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
        double left = Math.Min(from.X, to.X) - radius, right = Math.Max(from.X, to.X) + radius;
        double top = Math.Min(from.Y, to.Y) - radius / Flat, bottom = Math.Max(from.Y, to.Y) + radius / Flat;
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
        int Cover(int x, int y) =>
            (int)(Smooth((radius - Away(left + x + 0.5, top + y + 0.5, from, to)) / Math.Max(1, radius - core)) * most + 0.5);
    }
}
