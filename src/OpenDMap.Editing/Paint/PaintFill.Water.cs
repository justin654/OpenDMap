namespace OpenDMap.Editing;

/// <summary>Land under water, and water that is too weak to be what shows.</summary>
public static partial class PaintFill
{
    /// <summary>A tenth. The soft rest of an erased pond is weaker, and nobody sees it.</summary>
    private const int Seen = 26;

    /// <summary>What lies under water isn't seen, so a fill doesn't spread there. It only ends below the shore.</summary>
    private static void HideUnder(FillSquares squares, PaintTile water, int column, int row, Span<byte> share, Func<int, int, bool> fits)
    {
        using var rented = new RentedBytes(Count);
        var wet = rented.Span;
        WaterEdits.Total(water, wet);
        for (int v = 0; v < Math.Min(InTile, squares.Rows - row * InTile); v++)
            for (int u = 0; u < Math.Min(InTile, squares.Columns - column * InTile); u++)
            {
                int amount = 0;
                bool below = false;
                for (int i = 0; i < Square * Square; i++)
                {
                    int at = PixelOf(u, v, i);
                    amount += wet[at];
                    if (wet[at] < 128)
                        continue;
                    below |= share[at] > 0 && wet[at] < 255;
                    share[at] = 0;
                }
                squares.SetWater(column * InTile + u, row * InTile + v, amount, below && fits(column * InTile + u, row * InTile + v));
            }
    }

    /// <summary>
    /// Gives another look to a pond through which more of the land is seen than of its water. Null if there is none at this ground
    /// pixel, or if it is the shore of a stronger one.
    /// </summary>
    internal static GroundPaint? WeakPond(GroundPaint water, GroundPixels pixels, double x, double y, int source, FillOptions options,
        CancellationToken stop)
    {
        if (!Contains(water.Under, x, y) || StrongestPart(water, (int)x, (int)y) is not (>= 0 and var pond, _, <= 255 - Seen) || pond == source)
            return null;
        var old = new TopPaint(pond, GroundPaint.NotPainted);
        var reach = Reach(water, old, x, y, new(), byWater: true, stop, (_, _) => true);
        for (int row = 0; row < water.Rows; row++)
            for (int column = 0; column < water.Columns; column++)
                if (IsWetIn(reach, water, column, row))
                    return null;
        return OnPaint(water, old, pixels, x, y, source, options, stop);
    }

    /// <summary>Land that fills whole squares takes the water away there.</summary>
    private static GroundPaint WithoutWater(GroundPaint paint, FillSquares filled, int source, FillOptions options,
        CancellationToken stop) =>
        !options.Squares || paint.Water is not { } water || IsWater(paint, source) ? paint
            : WaterEdits.With(paint, PaintTiles.Change(water, PaintTiles.Everywhere, (column, row, tile) =>
            {
                if (tile is null)
                    return null;
                using var cover = new RentedBytes(Count);
                return Cover(filled, paint.Under, column, row, soft: false, options.Strength, cover.Span)
                    ? TileEdits.Put(tile, -1, cover.Span) : tile;
            }, stop));

    private static bool IsWetIn(FillSquares reach, GroundPaint water, int column, int row)
    {
        if (water.Tile(column, row) is not { } tile || !AnyInside(reach, column, row))
            return false;
        using var rented = new RentedBytes(Count);
        var wet = rented.Span;
        WaterEdits.Total(tile, wet);
        for (int i = 0; i < Count; i++)
            if (wet[i] >= 128 && reach.IsInside(column * InTile + i % Size / Square, row * InTile + i / Size / Square))
                return true;
        return false;
    }

    private static bool AnyInside(FillSquares reach, int column, int row)
    {
        for (int y = row * InTile; y < Math.Min(reach.Rows, (row + 1) * InTile); y++)
            for (int x = column * InTile; x < Math.Min(reach.Columns, (column + 1) * InTile); x++)
                if (reach.IsInside(x, y))
                    return true;
        return false;
    }
}
