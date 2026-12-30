using System.Collections.Immutable;

namespace OpenDMap.Editing;

/// <summary>Changes of <see cref="GroundPaint.Water"/>, and of the ground through it.</summary>
public static partial class WaterEdits
{
    private const int Count = PaintPlane.Count;

    /// <summary>For a client without any picture of water: about the colour and alpha that theirs have.</summary>
    public static readonly PaintSource Flat = new(PaintKind.Water, [], Tint: 0xCC0098A0);

    /// <summary>The water of a map, or none yet, and the number of this look there.</summary>
    public static (GroundPaint Paint, int Source) Of(GroundPaint paint, PaintSource look) =>
        PaintEdits.With(paint.Water ?? GroundPaint.None(paint.Under), look);

    /// <summary>A look that nothing is painted with is no change.</summary>
    public static GroundPaint With(GroundPaint paint, GroundPaint water)
    {
        var next = water.IsEmpty ? null : water;
        return next?.Tiles == paint.Water?.Tiles ? paint : paint with { Water = next };
    }

    /// <summary>The looks that show somewhere on the map, in the order they came.</summary>
    public static ImmutableArray<PaintSource> LooksOn(GroundPaint? paint)
    {
        if (paint?.Water is not { } water)
            return [];
        var used = water.Tiles.Distinct().SelectMany(row => row).SelectMany(tile => tile?.Parts ?? []).Select(p => p.Source).ToHashSet();
        return [.. water.Sources.Where((_, i) => used.Contains(i)).Distinct()];
    }

    /// <summary>Another picture, colour or alpha for all the water that looks like the first. Without any nothing changes.</summary>
    public static GroundPaint WithLook(GroundPaint paint, PaintSource from, PaintSource to)
    {
        if (paint.Water is not { } water || from == to || water.Sources.IndexOf(from) is var old && old < 0)
            return paint;
        int there = water.Sources.IndexOf(to);
        if (there < 0)
            return paint with { Water = water with { Sources = water.Sources.SetItem(old, to) } };
        byte[] all = new byte[Count];
        Array.Fill(all, (byte)255);
        return With(paint, PaintTiles.Change(water, PaintTiles.Everywhere,
            (_, _, tile) => tile?.Parts.Any(p => p.Source == old) == true ? TileEdits.Replace(tile, old, there, all) : tile, default));
    }

    /// <summary>The strengths of all its water together.</summary>
    internal static void Total(PaintTile? tile, Span<byte> to)
    {
        if (tile?.Parts is [var only])
        {
            only.Weight.Read(to);
            return;
        }
        to[..Count].Clear();
        using var weight = new RentedBytes(Count);
        foreach (var part in tile?.Parts ?? [])
        {
            part.Weight.Read(weight.Span);
            TileBytes.Add(to, weight.Span);
        }
    }

    /// <summary>The strengths of the water on a tile, or null if it has none.</summary>
    internal static byte[]? WeightsOn(GroundPaint? paint, int column, int row)
    {
        if (paint?.Water?.Tile(column, row) is not { } tile)
            return null;
        byte[] weights = new byte[Count];
        Total(tile, weights);
        return weights;
    }

    /// <summary>The water is most of what shows at this ground pixel.</summary>
    internal static bool IsWet(GroundPaint paint, double x, double y) => LookAt(paint, x, y) is not null;

    internal static PaintSource? LookAt(GroundPaint paint, double x, double y) =>
        paint.Water is { } water && PaintFill.Strongest(water, (int)x, (int)y).Source is >= 0 and var source ? water.Sources[source] : null;

    /// <summary>
    /// Water over the land that <see cref="PaintFill.Pixels"/> finds, or this look for the water that is at this ground pixel. Null if
    /// there is nothing to fill.
    /// </summary>
    public static GroundPaint? Fill(GroundPaint paint, PaintSource look, GroundColours colours, double x, double y, FillOptions options,
        CancellationToken stop)
    {
        var (water, own) = Of(paint, look);
        if (LookAt(paint, x, y) is { } there)
            return there != look && PaintFill.Pixels(water, colours, x, y, own, options, stop) is { } changed ? With(paint, changed) : null;
        if (PaintFill.WeakPond(water, colours.Pixels, x, y, own, options, stop) is { } other)
            return With(paint, other);
        // the fill is made on the ground, and then only what it covers is taken from it
        var (with, number) = PaintEdits.With(paint, look);
        if (PaintFill.Pixels(with, colours, x, y, number, options, stop) is not { } filled)
            return null;
        return With(paint, PaintTiles.Change(water, PaintTiles.Everywhere, (column, row, tile) =>
        {
            if (filled.Tile(column, row)?.Parts.FirstOrDefault(p => p.Source == number).Weight is not { } weight)
                return tile;
            using var cover = new RentedBytes(Count);
            weight.Read(cover.Span);
            // a pond that the fill goes around stays as it is
            return options.Squares ? TileEdits.Put(tile, own, cover.Span) : TileEdits.Replace(tile, -1, own, cover.Span);
        }, stop));
    }

    /// <summary>
    /// Takes away the water at this ground pixel and all of the same look that hangs together with it. Null if there is none.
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
            PaintTile? was = paint.Water!.Tile(column, row), now = left.Tile(column, row);
            if (ReferenceEquals(was, now))
                return tile;
            using var cover = new RentedBytes(Count);
            Gone(was, now, options, cover.Span);
            if (land >= 0)
                colours.Pixels.Limit(with.Sources[land], column, row, cover.Span);
            return TileEdits.Put(tile, own >= 0 && CornerPaint.Any(with, column, row) ? own : land, cover.Span);
        }, stop), left);
    }

    /// <summary>How strongly the ground must be covered so that it takes just the share that the water lost.</summary>
    private static void Gone(PaintTile? was, PaintTile? now, FillOptions options, Span<byte> cover)
    {
        Total(was, cover);
        if (now is null && !options.Squares)
            return;
        using var rented = new RentedBytes(Count);
        var left = rented.Span;
        Total(now, left);
        if (options.Squares)
        {
            PaintFill.CoverSquares(cover, left, options.Strength, cover);
            return;
        }
        for (int i = 0; i < Count; i++)
            cover[i] = left[i] == 255 ? (byte)0 : (byte)((cover[i] - left[i]) * 255 / (255 - left[i]));
    }
}
