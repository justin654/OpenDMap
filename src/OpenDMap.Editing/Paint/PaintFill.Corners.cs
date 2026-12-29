using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Fills on the corners of a blended ground.</summary>
public static partial class PaintFill
{
    /// <summary>The number of the texture on top at a corner of the original, or -1 if there is none.</summary>
    internal static int TopTexture(PaintedGround ground, int x, int y)
    {
        const int steps = PaintedGround.Corners - 1;
        foreach (var (column, row) in CornerPaint.BlocksOf(ground.Columns, ground.Rows, x, y))
        {
            int corner = x - column * steps + (y - row * steps) * PaintedGround.Corners;
            foreach (var part in ground.Blocks[row * ground.Columns + column].Reverse())
                if ((part.Corners >> corner & 1) != 0)
                    return part.Texture;
        }
        return -1;
    }

    /// <summary>The corners that show the same texture on top. Where pixel paint shows, it is filled instead.</summary>
    public static GroundPaint? Corners(GroundPaint paint, GroundPixels pixels, double x, double y, int source, bool everywhere,
        CancellationToken stop)
    {
        if (!Contains(paint.Under, x, y))
            return null;
        if (!CornerPaint.Takes(paint, source))
            throw new ArgumentException("Corners can't take a picture or a ground.");
        var old = Strongest(paint, (int)x, (int)y);
        if (old.Source >= 0)
            return source < 0 && IsOwn(paint, old.Source) ? null
                : OnPaint(paint, old, pixels, x, y, source, new(Everywhere: everywhere), stop);
        var ground = (PaintedGround)pixels.Base.File;
        int columns = paint.CornerColumns;
        int[] numbers = NumbersOf(ground);
        int[] tops = new int[columns * paint.CornerRows];
        Parallel.For(0, paint.CornerRows, new() { CancellationToken = stop }, row =>
        {
            for (int column = 0; column < columns; column++)
                tops[row * columns + column] = TopAt(column, row);
        });
        int nearest = (int)Math.Round(y / Apart) * columns + (int)Math.Round(x / Apart);
        return OnCorners(paint, tops, tops[nearest], x, y, source, everywhere, stop);

        // a number for what shows at a corner: painted sources come after all textures of the original
        int TopAt(int column, int row)
        {
            ushort painted = paint.Corner(column, row);
            if (painted == GroundPaint.HoleCorner)
                return -1;
            if (painted != GroundPaint.NotPainted)
                return ushort.MaxValue + painted;
            int texture = TopTexture(ground, column, row);
            return texture >= 0 && texture < numbers.Length ? numbers[texture] : texture;
        }
    }

    /// <summary>For each texture its number; one that is in the list twice has the same both times.</summary>
    private static int[] NumbersOf(PaintedGround ground)
    {
        var first = new Dictionary<(string, string), int>();
        int[] numbers = new int[ground.Textures.Count];
        for (int i = 0; i < numbers.Length; i++)
        {
            var key = (GameText.PathKey(ground.Textures[i].Ani), ground.Textures[i].Key);
            first.TryAdd(key, i);
            numbers[i] = first[key];
        }
        return numbers;
    }

    /// <summary>Begins at the corner with the wanted number in <paramref name="tops"/> that is nearest to the ground pixel.</summary>
    private static GroundPaint? OnCorners(GroundPaint paint, int[] tops, int wanted, double x, double y, int source, bool everywhere,
        CancellationToken stop)
    {
        int columns = paint.CornerColumns, left = (int)x / Apart, top = (int)y / Apart;
        var squares = new FillSquares(columns, paint.CornerRows);
        for (int i = 0; i < tops.Length; i++)
            if (tops[i] == wanted)
                squares.SetThere(i % columns, i / columns, fits: true);
        var (startX, startY) = Enumerable.Range(0, 4).Select(i => (X: left + i % 2, Y: top + i / 2))
            .Where(c => tops[c.Y * columns + c.X] == wanted)
            .MinBy(c => Math.Pow(c.X * Apart - x, 2) + Math.Pow(c.Y * Apart - y, 2));
        squares.Spread(startX, startY, everywhere, stop);
        var next = CornerPaint.Set(paint, squares.Inside, CornerPaint.ValueOf(paint, source));
        return ReferenceEquals(next, paint) ? null : next;
    }
}
