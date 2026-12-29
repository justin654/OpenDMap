namespace OpenDMap.Editing;

/// <summary>Changes of <see cref="GroundPaint.Water"/>, and of the ground through it.</summary>
public static partial class WaterEdits
{
    private const int Count = PaintPlane.Count;

    /// <summary>For a client without any picture of water: about the colour and alpha that theirs have.</summary>
    public static readonly PaintSource Flat = new(PaintKind.Water, [], Tint: 0xCC0098A0);

    /// <summary>The water of a map, which keeps its look, or none yet that would look like this.</summary>
    public static GroundPaint Of(GroundPaint paint, PaintSource look) =>
        paint.Water ?? GroundPaint.None(paint.Under) with { Sources = [look] };

    public static GroundPaint With(GroundPaint paint, GroundPaint water)
    {
        var next = water.IsEmpty ? null : water;
        return ReferenceEquals(next, paint.Water) ? paint : paint with { Water = next };
    }

    /// <summary>Another picture, colour or alpha for all of the water. Without water nothing changes.</summary>
    public static GroundPaint WithLook(GroundPaint paint, PaintSource look) =>
        paint.Water is { } water && water.Sources[0] != look ? paint with { Water = water with { Sources = [look] } } : paint;

    /// <summary>The strengths of the water on a tile, or null if it has none.</summary>
    internal static byte[]? WeightsOn(GroundPaint? paint, int column, int row)
    {
        if (paint?.Water?.Tile(column, row) is not { } tile)
            return null;
        byte[] weights = new byte[Count];
        tile.Parts[0].Weight.Read(weights);
        return weights;
    }

    /// <summary>The water is most of what shows at this ground pixel.</summary>
    internal static bool IsWet(GroundPaint paint, double x, double y) =>
        paint.Water is { } water && PaintFill.Strongest(water, (int)x, (int)y).Source >= 0;

    /// <summary>Water over what <see cref="PaintFill.Pixels"/> finds. Null if there is nothing to fill, or water already.</summary>
    public static GroundPaint? Fill(GroundPaint paint, PaintSource look, GroundColours colours, double x, double y, FillOptions options,
        CancellationToken stop)
    {
        if (IsWet(paint, x, y))
            return null;
        // the fill is made on the ground, and then only what it covers is taken from it
        var (with, number) = PaintEdits.With(paint, look);
        if (PaintFill.Pixels(with, colours, x, y, number, options, stop) is not { } filled)
            return null;
        return With(paint, PaintTiles.Change(Of(paint, look), PaintTiles.Everywhere, (column, row, tile) =>
        {
            if (filled.Tile(column, row)?.Parts.FirstOrDefault(p => p.Source == number).Weight is not { } weight)
                return tile;
            using var cover = new RentedBytes(Count);
            weight.Read(cover.Span);
            return TileEdits.Put(tile, 0, cover.Span);
        }, stop));
    }

    /// <summary>
    /// Takes away the water at this ground pixel and all that hangs together with it. Null if there is none.
    /// </summary>
    /// <param name="source">What comes in its place; -1 is the original. Null leaves the ground below as it is.</param>
    public static GroundPaint? Drain(GroundPaint paint, GroundColours colours, double x, double y, int? source, FillOptions options,
        CancellationToken stop)
    {
        if (!IsWet(paint, x, y) || PaintFill.Pixels(paint.Water!, colours, x, y, -1, options, stop) is not { } left)
            return null;
        if (source is not { } land)
            return With(paint, left);
        var (with, own) = land < 0 ? PaintEdits.WithOriginal(paint) : (paint, -1);
        return With(PaintTiles.Change(with, PaintTiles.Everywhere, (column, row, tile) =>
        {
            PaintPlane? was = paint.Water!.Tile(column, row)?.Parts[0].Weight, now = left.Tile(column, row)?.Parts[0].Weight;
            if (was is null || ReferenceEquals(was, now))
                return tile;
            using var cover = new RentedBytes(Count);
            Gone(was, now, cover.Span);
            if (land >= 0)
                colours.Pixels.Limit(with.Sources[land], column, row, cover.Span);
            return TileEdits.Put(tile, own >= 0 && CornerPaint.Any(with, column, row) ? own : land, cover.Span);
        }, stop), left);
    }

    /// <summary>How strongly the ground must be covered so that it takes just the share that the water lost.</summary>
    private static void Gone(PaintPlane was, PaintPlane? now, Span<byte> cover)
    {
        was.Read(cover);
        if (now is null)
            return;
        using var rented = new RentedBytes(Count);
        var left = rented.Span;
        now.Read(left);
        for (int i = 0; i < Count; i++)
            cover[i] = left[i] == 255 ? (byte)0 : (byte)((cover[i] - left[i]) * 255 / (255 - left[i]));
    }
}
