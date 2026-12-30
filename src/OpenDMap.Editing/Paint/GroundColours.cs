namespace OpenDMap.Editing;

/// <summary>The mean blue, green, red and alpha of each 16 x 16 pixels of the original ground. It never changes.</summary>
public sealed class GroundColours
{
    internal const int Square = 16, InTile = PaintPlane.Size / Square;

    /// <summary>The middle of the square that a ground pixel is in.</summary>
    internal static double MiddleOf(double at) => (Math.Floor(at / Square) + 0.5) * Square;

    /// <summary>By tiles, since a large new map has millions of squares without any ground. Null where all is clear.</summary>
    private readonly uint[]?[] tiles;
    private readonly int columns;

    internal GroundPixels Pixels { get; }

    private GroundColours(GroundPixels pixels, uint[]?[] tiles, int columns)
    {
        Pixels = pixels;
        this.tiles = tiles;
        this.columns = columns;
    }

    /// <summary>Slow; for a background thread.</summary>
    public static GroundColours Of(GroundPixels pixels, CancellationToken stop)
    {
        var empty = GroundPaint.None(pixels.Base.Stamp);
        var tiles = new uint[]?[empty.Columns * empty.Rows];
        Parallel.For(0, tiles.Length, new() { CancellationToken = stop }, () => new byte[PaintPlane.Count * 4], (i, _, colours) =>
        {
            pixels.Tile(null, i % empty.Columns, i / empty.Columns, colours);
            if (colours.AsSpan().ContainsAnyExcept((byte)0))
                tiles[i] = Means(colours);
            return colours;
        }, _ => { });
        return new(pixels, tiles, empty.Columns);
    }

    private static uint[] Means(byte[] colours)
    {
        uint[] means = new uint[InTile * InTile];
        for (int i = 0; i < means.Length; i++)
        {
            int blue = 0, green = 0, red = 0, alpha = 0;
            for (int y = 0; y < Square; y++)
            {
                var line = colours.AsSpan(((i / InTile * Square + y) * PaintPlane.Size + i % InTile * Square) * 4, Square * 4);
                for (int x = 0; x < line.Length; x += 4)
                {
                    int strength = line[x + 3];
                    blue += line[x] * strength;
                    green += line[x + 1] * strength;
                    red += line[x + 2] * strength;
                    alpha += strength;
                }
            }
            if (alpha > 0)
                means[i] = (uint)(blue / alpha | green / alpha << 8 | red / alpha << 16 | alpha / (Square * Square) << 24);
        }
        return means;
    }

    /// <summary>No square of the ground is mostly clear, with this paint on it. Slow if much is painted.</summary>
    internal bool AreWhole(GroundPaint? paint)
    {
        var under = Pixels.Base.Stamp;
        int wide = under.Columns * under.PieceSize / Square, high = under.Rows * under.PieceSize / Square;
        return Parallel.For(0, tiles.Length, () => new byte[PaintPlane.Count * 4], (i, loop, colours) =>
        {
            int column = i % columns, row = i / columns;
            uint[]? means = tiles[i];
            if (GroundChecks.IsPainted(paint, column, row))
            {
                Pixels.Tile(paint, column, row, colours);
                means = Means(colours);
            }
            for (int y = 0; y < Math.Min(InTile, high - row * InTile); y++)
                for (int x = 0; x < Math.Min(InTile, wide - column * InTile); x++)
                    if (means is null || means[y * InTile + x] >> 24 < 128)
                        loop.Stop();
            return colours;
        }, _ => { }).IsCompleted;
    }

    /// <summary>Blue, green, red, alpha from the lowest byte on. In squares from the ground's top left.</summary>
    internal uint this[int x, int y] => tiles[y / InTile * columns + x / InTile]?[y % InTile * InTile + x % InTile] ?? 0;

    /// <summary>The colours are at most so far apart, all three together. Ground and no ground are never alike.</summary>
    internal static bool Alike(uint a, uint b, int most)
    {
        bool clear = a >> 24 < 128;
        if (clear != b >> 24 < 128)
            return false;
        return clear || Apart(a, b, 0) + Apart(a, b, 8) + Apart(a, b, 16) <= most;

        static int Apart(uint a, uint b, int shift) => Math.Abs((int)(a >> shift & 255) - (int)(b >> shift & 255));
    }
}
