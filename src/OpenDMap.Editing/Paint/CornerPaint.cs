using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public static partial class CornerPaint
{
    /// <summary>A block has 5 x 5 corners, 64 pixels apart; its last ones are the first ones of the next.</summary>
    private const int Side = PaintedGround.Corners, Steps = Side - 1, Apart = PaintedGround.BlockSize / Steps;
    private const uint AllCorners = (1u << Side * Side) - 1;

    /// <summary>Corners hold textures and holes. A picture or a ground can only be painted on pixels.</summary>
    public static bool Takes(GroundPaint paint, int source) =>
        paint.Under.Blended && (source < 0 || paint.Sources[source] is { Kind: PaintKind.Texture or PaintKind.Empty, IsCliff: false });

    /// <param name="corners">x + y * <see cref="GroundPaint.CornerColumns"/>.</param>
    /// <param name="value">As in <see cref="GroundPaint.Corners"/>.</param>
    public static GroundPaint Set(GroundPaint paint, IEnumerable<int> corners, ushort value)
    {
        int columns = paint.CornerColumns;
        return paint.WithCorners([.. corners.Select(c => (c % columns, c / columns, value))]);
    }

    internal static ushort ValueOf(GroundPaint paint, int source)
    {
        if (source < 0)
            return GroundPaint.NotPainted;
        return paint.Sources[source].Kind == PaintKind.Empty ? GroundPaint.HoleCorner : checked((ushort)(GroundPaint.FirstSource + source));
    }

    /// <summary>
    /// Takes the pixel paint above the corners away, since what is painted last is on top. <paramref name="set"/> has all corners of this
    /// stroke; the new ones are added.
    /// </summary>
    internal static GroundPaint Paint(GroundPaint before, GroundPaint now, IEnumerable<int> corners, HashSet<int> set, int source)
    {
        int[] added = [.. corners.Where(set.Add)];
        if (added.Length == 0)
            return now;
        int columns = before.CornerColumns;
        now = Set(now, added, ValueOf(now, source));
        var blocks = added.SelectMany(c => BlocksOf(before.Under.Columns, before.Under.Rows, c % columns, c / columns)).Distinct()
            .Where(b => before.Tile(b.Column, b.Row) is not null);
        return now.WithTiles([.. blocks.Select(b =>
        {
            byte[] cover = new byte[PaintPlane.Count];
            Cover(Bits(b.Column, b.Row, (x, y) => set.Contains(x + y * columns)), cover);
            return (b.Column, b.Row, TileEdits.Put(before.Tile(b.Column, b.Row), -1, cover));
        })]);
    }

    /// <summary>The up to four blocks that share a corner. A block is a tile.</summary>
    internal static IEnumerable<(int Column, int Row)> BlocksOf(int columns, int rows, int x, int y)
    {
        for (int row = Math.Max(0, y - 1) / Steps; row <= Math.Min(y / Steps, rows - 1); row++)
            for (int column = Math.Max(0, x - 1) / Steps; column <= Math.Min(x / Steps, columns - 1); column++)
                yield return (column, row);
    }

    /// <summary>One bit for each corner of a block that fits.</summary>
    internal static uint Bits(int column, int row, Func<int, int, bool> fits)
    {
        uint bits = 0;
        for (int i = 0; i < Side * Side; i++)
            if (fits(column * Steps + i % Side, row * Steps + i / Side))
                bits |= 1u << i;
        return bits;
    }

    /// <summary>One of the block's own corners is painted, so <see cref="Block"/> gives something else than the original.</summary>
    internal static bool Any(GroundPaint paint, int column, int row)
    {
        for (int y = row * Steps; y <= row * Steps + Steps; y++)
            if ((uint)y < (uint)paint.CornerRows && (uint)column < (uint)paint.Under.Columns
                && paint.Corners[y].AsSpan(column * Steps, Side).ContainsAnyExcept(GroundPaint.NotPainted))
                return true;
        return false;
    }

    /// <summary>
    /// The corners a brush takes at this ground pixel, or on the straight line to it: those inside it, at least the nearest.
    /// </summary>
    public static ImmutableArray<(int X, int Y)> Under(PaintBase ground, (double X, double Y)? from, double x, double y, double widthPixels)
    {
        if (!ground.Stamp.Blended)
            return [];
        var (startX, startY) = from ?? (x, y);
        double radius = widthPixels / 2;
        int columns = ground.Stamp.Columns * Steps, rows = ground.Stamp.Rows * Steps;
        int left = First(Math.Min(startX, x) - radius), right = Last(Math.Max(startX, x) + radius, columns);
        int top = First(Math.Min(startY, y) - radius / 2), bottom = Last(Math.Max(startY, y) + radius / 2, rows);
        var found = new HashSet<(int X, int Y)>();
        for (int row = top; row <= bottom; row++)
            for (int column = left; column <= right; column++)
                if (PaintStroke.Away(column * Apart, row * Apart, (startX, startY), (x, y)) <= radius)
                    found.Add((column, row));
        // a thin brush can pass between them all
        if (radius < 1.2 * Apart)
            AddNearest(found, (startX, startY), (x, y), columns, rows);
        return [.. found.OrderBy(c => (c.Y, c.X))];

        static int First(double at) => (int)Math.Ceiling(Math.Max(0, at / Apart));
        static int Last(double at, int most) => (int)Math.Floor(Math.Min(most, at / Apart));
    }

    private static void AddNearest(HashSet<(int X, int Y)> found, (double X, double Y) from, (double X, double Y) to, int columns, int rows)
    {
        int steps = (int)Math.Ceiling(Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)));
        for (int i = 0; i <= steps; i++)
        {
            double part = steps == 0 ? 1 : (double)i / steps;
            double x = from.X + (to.X - from.X) * part, y = from.Y + (to.Y - from.Y) * part;
            if (x >= 0 && y >= 0 && x < columns * Apart && y < rows * Apart)
                found.Add(((int)Math.Round(x / Apart), (int)Math.Round(y / Apart)));
        }
    }

    /// <summary>If it is so small that it has none, the one nearest to its middle.</summary>
    internal static List<int> Inside(GroundPaint paint, PixelRect box, SoftShape shape)
    {
        int columns = paint.CornerColumns, rows = paint.CornerRows;
        var found = new List<int>();
        for (int y = Math.Max(0, box.Top) / Apart; y < rows && y * Apart < box.Bottom; y++)
            for (int x = Math.Max(0, box.Left) / Apart; x < columns && x * Apart < box.Right; x++)
                if (shape.Has(x * Apart, y * Apart))
                    found.Add(x + y * columns);
        if (found.Count > 0)
            return found;
        int middleX = (box.Left + box.Right) / 2, middleY = (box.Top + box.Bottom) / 2;
        if (middleX >= 0 && middleY >= 0 && middleX < (columns - 1) * Apart && middleY < (rows - 1) * Apart)
            found.Add((middleX + Apart / 2) / Apart + (middleY + Apart / 2) / Apart * columns);
        return found;
    }

    /// <summary><paramref name="number"/> gives the texture number of a source. An untouched block gives its own array back.</summary>
    /// <remarks>
    /// Each corner goes only by the corners around it, so two blocks always agree about a corner they share. A painted texture also
    /// lies under the higher ones beside it, so nothing old shows between two painted corners.
    /// </remarks>
    public static PaintedPart[] Block(PaintedPart[] original, GroundPaint paint, int column, int row, Func<int, ushort> number)
    {
        if (!Any(paint, column, row))
            return original;
        // the 5 x 5 corners and those around them; outside the ground there are none, which counts as painted
        const int wide = Side + 2, outside = -1;
        Span<int> around = stackalloc int[wide * wide];
        for (int i = 0; i < around.Length; i++)
        {
            int x = column * Steps + i % wide - 1, y = row * Steps + i / wide - 1;
            around[i] = (uint)x < (uint)paint.CornerColumns && (uint)y < (uint)paint.CornerRows ? paint.Corners[y][x] : outside;
        }
        uint gone = 0; // the corners where nothing of the original is left
        var painted = new SortedDictionary<int, uint>();
        for (int i = 0; i < Side * Side; i++)
        {
            int at = (i / Side + 1) * wide + i % Side + 1, own = around[at];
            if (own == GroundPaint.NotPainted)
                continue;
            bool besideOriginal = false;
            for (int n = 0; n < 9; n++)
            {
                int near = around[at + (n / 3 - 1) * wide + n % 3 - 1];
                besideOriginal |= near == GroundPaint.NotPainted;
                if (own != GroundPaint.HoleCorner && near >= GroundPaint.FirstSource && near <= own)
                    painted[near] = painted.GetValueOrDefault(near) | 1u << i;
            }
            if (own == GroundPaint.HoleCorner || !besideOriginal)
                gone |= 1u << i;
        }
        var parts = new List<PaintedPart>();
        foreach (var part in original)
            if ((part.Corners & ~gone & AllCorners) != 0)
                parts.Add(part with { Corners = part.Corners & ~gone });
        // If the paint lies over the original in the next block but over nothing in this one, its edge at a hole would look different on
        // both sides, so here its lowest texture comes twice.
        if (parts.Count == 0 && painted.Values.Aggregate(0u, (all, corners) => all | corners) != AllCorners)
            parts.AddRange(painted.Take(1).Select(ToPart));
        parts.AddRange(painted.Select(ToPart));
        return [.. parts];

        PaintedPart ToPart(KeyValuePair<int, uint> texture) => new(number(texture.Key - GroundPaint.FirstSource), texture.Value);
    }
}
