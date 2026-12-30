namespace OpenDMap.Editing;

/// <summary>What only a fill of whole squares needs: it leaves nothing else in them, so it has to be careful which ones it takes.</summary>
public static partial class PaintFill
{
    /// <summary>
    /// Leaves out the squares in which mostly something else shows, but not the one where the fill starts. The bare ground at the soft rim
    /// of a paint is no such thing, for the rim goes with the paint.
    /// </summary>
    private static void HideUnderOthers(GroundPaint paint, int column, int row, TopPaint old, (int X, int Y) start, Span<byte> share)
    {
        PaintTile? tile = paint.Tile(column, row), water = paint.Water?.Tile(column, row);
        if (tile is null && water is null && !CornerPaint.Any(paint, column, row))
            return;
        using RentedBytes ofPart = new(Count), ofOthers = new(Count), below = new(Count);
        Span<byte> weight = ofPart.Span, others = ofOthers.Span, rest = below.Span;
        others.Clear();
        rest.Fill(255);
        foreach (var part in tile?.Parts ?? [])
        {
            if (part.Source == old.Source || old.IsOriginal && IsOwn(paint, part.Source))
                continue;
            part.Weight.Read(weight);
            TileBytes.Subtract(rest, weight);
            for (int i = 0; i < Count; i++)
                others[i] = Math.Max(others[i], weight[i]);
        }
        if (old.Source < 0)
            for (int i = 0; i < Count; i++) // other corners
                others[i] = (byte)Math.Max(others[i], rest[i] - share[i]);
        if (water is not null)
        {
            WaterEdits.Total(water, weight);
            for (int i = 0; i < Count; i++)
                if (weight[i] >= 128)
                    others[i] = 255;
        }
        for (int v = 0; v < InTile; v++)
            for (int u = 0; u < InTile; u++)
            {
                int stronger = 0;
                for (int i = 0; i < Square * Square; i++)
                {
                    int at = PixelOf(u, v, i);
                    if (others[at] > share[at])
                        stronger++;
                }
                if (stronger <= Square * Square / 2 || (column * InTile + u, row * InTile + v) == start)
                    continue;
                for (int line = 0; line < Square; line++)
                    share.Slice(PixelOf(u, v, line * Square), Square).Clear();
            }
    }

    /// <summary>
    /// How strongly the ground must be covered where water went, so that of what was seen of it only the rest that
    /// <paramref name="strength"/> leaves is still seen.
    /// </summary>
    /// <param name="was">The water before.</param>
    internal static void CoverSquares(ReadOnlySpan<byte> was, ReadOnlySpan<byte> left, int strength, Span<byte> cover)
    {
        int rest = 255 - TileEdits.MostOf(strength);
        for (int v = 0; v < InTile; v++)
            for (int u = 0; u < InTile; u++)
            {
                bool changed = false;
                for (int line = 0; line < Square; line++)
                {
                    int at = PixelOf(u, v, line * Square);
                    changed |= !was.Slice(at, Square).SequenceEqual(left.Slice(at, Square));
                }
                for (int i = 0; i < Square * Square; i++)
                {
                    int at = PixelOf(u, v, i);
                    cover[at] = !changed || left[at] == 255 ? (byte)0
                        : (byte)Math.Clamp(255 - (255 - was[at]) * rest / (255 - left[at]), 0, 255);
                }
            }
    }

    /// <summary>A pixel of a square, both numbered row by row, on its tile.</summary>
    private static int PixelOf(int x, int y, int number) => (y * Square + number / Square) * Size + x * Square + number % Square;
}
