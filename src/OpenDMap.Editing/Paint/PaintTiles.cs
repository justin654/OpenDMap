namespace OpenDMap.Editing;

/// <summary>Goes through the tiles of a paint.</summary>
internal static class PaintTiles
{
    private const int Size = PaintPlane.Size;
    public static readonly PixelRect Everywhere = new(0, 0, int.MaxValue, int.MaxValue);

    /// <summary>In pixels of the tile, and only on the ground: a tile may hang over it.</summary>
    public static PixelRect Part(GroundStamp under, PixelRect area, int column, int row)
    {
        int right = Math.Min(area.Right, under.Columns * under.PieceSize), bottom = Math.Min(area.Bottom, under.Rows * under.PieceSize);
        return Part(column, row, new(area.Left, area.Top, right, bottom));
    }

    public static PixelRect Part(int column, int row, PixelRect area)
    {
        int x = column * Size, y = row * Size;
        int left = Math.Clamp(area.Left - x, 0, Size), top = Math.Clamp(area.Top - y, 0, Size);
        return new(left, top, Math.Clamp(area.Right - x, left, Size), Math.Clamp(area.Bottom - y, top, Size));
    }

    /// <summary>Changes the tiles that touch an area of ground pixels, several at once if there are many.</summary>
    public static GroundPaint Change(GroundPaint paint, PixelRect area, Func<int, int, PaintTile?, PaintTile?> change,
        CancellationToken stop, IProgress<double>? progress = null)
    {
        int left = Math.Max(0, area.Left) / Size, top = Math.Max(0, area.Top) / Size;
        int columns = Math.Min(paint.Columns, Up(area.Right)) - left, rows = Math.Min(paint.Rows, Up(area.Bottom)) - top;
        if (columns <= 0 || rows <= 0 || area.Right <= area.Left || area.Bottom <= area.Top)
            return paint;
        var made = new PaintTile?[columns * rows];
        int done = 0;
        if (made.Length > 8)
            Parallel.For(0, made.Length, new() { CancellationToken = stop }, Make);
        else
            for (int i = 0; i < made.Length; i++)
            {
                stop.ThrowIfCancellationRequested();
                Make(i);
            }
        return paint.WithTiles([.. made.Select((tile, i) => (left + i % columns, top + i / columns, tile))]);

        static int Up(int pixels) => (int)(((long)pixels + Size - 1) / Size);

        void Make(int i)
        {
            int column = left + i % columns, row = top + i / columns;
            made[i] = change(column, row, paint.Tiles[row][column]);
            if (progress is null)
                return;
            int now = Interlocked.Increment(ref done);
            if (now * 100L / made.Length > (now - 1) * 100L / made.Length)
                progress.Report((double)now / made.Length);
        }
    }
}
