using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// What shows at a ground pixel: a source, or -1 and what is painted on the corners there. <see cref="GroundPaint.NotPainted"/>: the
/// original.
/// </summary>
internal readonly record struct TopPaint(int Source, ushort Corner)
{
    public bool IsOriginal => Source < 0 && Corner == GroundPaint.NotPainted;
}

/// <param name="Tolerance">0 to 100: how much the colours of the original may differ.</param>
/// <param name="Strength">In percent.</param>
/// <param name="Everywhere">Also what doesn't hang together with the start.</param>
/// <param name="Squares">Whole squares without a soft edge, and nothing but the fill in them.</param>
public sealed record FillOptions(int Tolerance = 0, int Strength = 100, bool Everywhere = false, bool Squares = false);

/// <summary>
/// Fills what hangs together. Returns null if there is nothing to fill at that ground pixel. Slow; for a background thread.
/// </summary>
public static partial class PaintFill
{
    private const int Size = PaintPlane.Size, Count = PaintPlane.Count, Square = GroundColours.Square, InTile = GroundColours.InTile;
    private const int Apart = Size / (PaintedGround.Corners - 1);

    /// <summary>
    /// Where the original was brought back over painted corners it is a source of its own, see <see cref="IsOwn"/>. Several waters are
    /// together against the land.
    /// </summary>
    internal static TopPaint Strongest(GroundPaint paint, int x, int y)
    {
        var (source, most, below) = StrongestPart(paint, x, y);
        if (IsWater(paint, source) ? below < 128 : most > below)
            return new(source, GroundPaint.NotPainted);
        return new(-1, paint.Under.Blended ? StrongestCorner(paint, x, y) : GroundPaint.NotPainted);
    }

    private static (int Source, int Most, int Below) StrongestPart(GroundPaint paint, int x, int y)
    {
        int most = 0, rest = 255, source = -1;
        byte[] weight = new byte[Count];
        foreach (var part in paint.Tile(x / Size, y / Size)?.Parts ?? [])
        {
            part.Weight.Read(weight);
            int here = weight[y % Size * Size + x % Size];
            rest -= here;
            if (here > most)
            {
                most = here;
                source = part.Source;
            }
        }
        return (source, most, rest);
    }

    private static ushort StrongestCorner(GroundPaint paint, int x, int y)
    {
        int inSquare = y % Apart * Apart + x % Apart;
        return Enumerable.Range(0, 4)
            .GroupBy(i => paint.Corner(x / Apart + i % 2, y / Apart + i / 2), i => CornerPaint.Shares[1 << i][inSquare])
            .MaxBy(shares => shares.Sum())!.Key;
    }

    private static bool IsWater(GroundPaint paint, int source) => source >= 0 && paint.Sources[source].Kind == PaintKind.Water;

    /// <summary>The original, painted over something.</summary>
    internal static bool IsOwn(GroundPaint paint, int source) => source >= 0 && paint.Sources[source].Kind == PaintKind.Ground
        && paint.Sources[source].Equals(PaintEdits.OwnGround(paint.Under));

    /// <summary>What shows at that ground pixel, and all that hangs together with it.</summary>
    /// <param name="source">-1 is the original.</param>
    public static GroundPaint? Pixels(GroundPaint paint, GroundColours colours, double x, double y, int source, FillOptions options,
        CancellationToken stop)
    {
        if (!Contains(paint.Under, x, y))
            return null;
        var old = Strongest(paint, (int)x, (int)y);
        if (old.Source >= 0 && !IsOwn(paint, old.Source))
            return OnPaint(paint, old, colours.Pixels, x, y, source, options, stop);
        old = old with { Source = -1 };
        bool takes = CornerPaint.Takes(paint, source);
        if (old.IsOriginal ? source < 0 : takes && CornerPaint.ValueOf(paint, source) == old.Corner)
            return null;
        // what is painted on corners is best filled there: over its soft edge pixels would leave a trace of it
        if (!old.IsOriginal && options.Strength >= 100 && takes && !options.Squares)
        {
            int[] fits = [.. paint.Corners.SelectMany(row => row).Select(value => value == old.Corner ? 1 : 0)];
            return OnCorners(paint, fits, 1, x, y, source, options.Everywhere, stop);
        }
        return BelowPaint(paint, old, colours, x, y, source, options, stop);
    }

    /// <summary>One source of the pixel paint is replaced by another.</summary>
    private static GroundPaint? OnPaint(GroundPaint paint, TopPaint old, GroundPixels pixels, double x, double y, int source,
        FillOptions options, CancellationToken stop)
    {
        if (old.Source == source)
            return null;
        var filled = Reach(paint, old, x, y, options, IsWater(paint, source), stop, (_, _) => true);
        var (with, original) = PaintEdits.WithOriginal(paint);
        var next = PaintTiles.Change(with, PaintTiles.Everywhere, (column, row, tile) =>
        {
            using var cover = new RentedBytes(Count);
            if (!Cover(filled, paint.Under, column, row, soft: false, options.Strength, cover.Span))
                return tile;
            if (source >= 0)
                pixels.Limit(with.Sources[source], column, row, cover.Span);
            int to = source < 0 && CornerPaint.Any(with, column, row) ? original : source;
            return options.Squares ? TileEdits.Put(tile, to, cover.Span) : TileEdits.Replace(tile, old.Source, to, cover.Span);
        }, stop);
        return ReferenceEquals(next, with) ? null : WithoutWater(next, filled, source, options, stop);
    }

    /// <summary>Fills the original by its colours, or a texture that was painted on corners.</summary>
    private static GroundPaint? BelowPaint(GroundPaint paint, TopPaint old, GroundColours colours, double x, double y, int source,
        FillOptions options, CancellationToken stop)
    {
        uint colour = colours[(int)x / Square, (int)y / Square];
        var filled = Reach(paint, old, x, y, options, IsWater(paint, source), stop,
            (u, v) => !old.IsOriginal || GroundColours.Alike(colours[u, v], colour, 3 * options.Tolerance));
        var pixels = colours.Pixels;
        var (with, original, hole) = WithBelow(paint, pixels);
        var next = PaintTiles.Change(with, PaintTiles.Everywhere, (column, row, tile) =>
        {
            using var cover = new RentedBytes(Count);
            if (!Cover(filled, paint.Under, column, row, soft: old.IsOriginal && !options.Squares, options.Strength, cover.Span))
                return tile;
            if (source >= 0)
                pixels.Limit(with.Sources[source], column, row, cover.Span);
            bool corners = CornerPaint.Any(with, column, row);
            if (options.Squares)
                return TileEdits.Put(tile, source < 0 && corners ? original : source, cover.Span);
            if (!corners)
                return TileEdits.Replace(tile, -1, source, cover.Span);
            // the corners' soft edges mix with what is filled: all becomes pixel paint, so that just this one can go
            var flat = new PaintTile([.. CornerPaint.Flat(with, (PaintedGround)pixels.Base.File, pixels.Files, column, row)
                .Select(f => new PaintPart(with.Sources.IndexOf(f.Source), f.Weight))]);
            int now = old.Corner switch
            {
                GroundPaint.NotPainted => original,
                GroundPaint.HoleCorner => hole,
                _ => old.Corner - GroundPaint.FirstSource,
            };
            var replaced = TileEdits.Replace(flat, now, source < 0 ? original : source, cover.Span);
            return ReferenceEquals(replaced, flat) ? tile : replaced;
        }, stop);
        return ReferenceEquals(next, with) ? null : WithoutWater(next, filled, source, options, stop);
    }

    internal static bool Contains(GroundStamp under, double x, double y) =>
        x >= 0 && y >= 0 && x < under.Columns * under.PieceSize && y < under.Rows * under.PieceSize;

    private static (int Columns, int Rows) SquaresOf(GroundStamp under) =>
        (under.Columns * under.PieceSize / Square, under.Rows * under.PieceSize / Square);

    /// <summary>The squares that are filled.</summary>
    /// <param name="byWater">New water, which doesn't mix with a pond that it goes around.</param>
    /// <param name="fits">The fill can spread over such a square.</param>
    private static FillSquares Reach(GroundPaint paint, TopPaint old, double x, double y, FillOptions options, bool byWater,
        CancellationToken stop, Func<int, int, bool> fits)
    {
        var (columns, rows) = SquaresOf(paint.Under);
        var start = (X: (int)x / Square, Y: (int)y / Square);
        var squares = new FillSquares(columns, rows, withWater: paint.Water is not null);
        PaintTiles.Change(paint, PaintTiles.Everywhere, (column, row, tile) =>
        {
            using var share = new RentedBytes(Count);
            Share(paint, tile, column, row, old, share.Span);
            if (paint.Water?.Tile(column, row) is { } water)
                HideUnder(squares, water, column, row, share.Span, fits);
            if (options.Squares)
                HideUnderOthers(paint, column, row, old, start, share.Span);
            for (int v = row * InTile; v < Math.Min(rows, (row + 1) * InTile); v++)
                for (int u = column * InTile; u < Math.Min(columns, (column + 1) * InTile); u++)
                    if (AnyIn(share.Span, u % InTile, v % InTile))
                        squares.SetThere(u, v, fits(u, v));
            return tile;
        }, stop);
        // it may start on a square that is mostly another paint, but never on one without any of what is filled
        squares.Spread(start.X, start.Y, options.Everywhere, stop);
        squares.CloseHoles(ponds: !byWater && !options.Squares, onlyThere: options.Squares, stop);
        if (!options.Squares)
            squares.SpreadBelow(stop);
        return squares;
    }

    /// <summary>With the original, a hole and the textures below painted corners among the sources; -1 if no corner is painted.</summary>
    private static (GroundPaint Paint, int Original, int Hole) WithBelow(GroundPaint paint, GroundPixels pixels)
    {
        var (with, original) = PaintEdits.WithOriginal(paint);
        if (original < 0)
            return (with, -1, -1);
        (with, int hole) = PaintEdits.With(with, PaintSource.Hole);
        for (int row = 0; row < paint.Under.Rows; row++)
            for (int column = 0; column < paint.Under.Columns; column++)
                if (CornerPaint.Any(paint, column, row))
                    foreach (var texture in CornerPaint.AtHoles((PaintedGround)pixels.Base.File, pixels.Files, column, row))
                        (with, _) = PaintEdits.With(with, texture);
        return (with, original, hole);
    }

    /// <summary>How much of what is filled shows at each pixel, or at least whether any does.</summary>
    private static void Share(GroundPaint paint, PaintTile? tile, int column, int row, TopPaint old, Span<byte> to)
    {
        to.Clear();
        if (old.Source >= 0)
        {
            foreach (var part in tile?.Parts ?? [])
                if (part.Source == old.Source)
                    part.Weight.Read(to);
            return;
        }
        if (CornerPaint.Any(paint, column, row))
            CornerPaint.Cover(CornerPaint.Bits(column, row, (x, y) => paint.Corner(x, y) == old.Corner), to);
        else if (old.IsOriginal)
            to.Fill(255);
        if (tile is null)
            return;
        using var weight = new RentedBytes(Count);
        using var rest = new RentedBytes(Count);
        rest.Span.Fill(255);
        foreach (var part in tile.Parts)
        {
            part.Weight.Read(weight.Span);
            TileBytes.Subtract(rest.Span, weight.Span);
        }
        var left = rest.Span;
        for (int i = 0; i < Count; i++)
            to[i] = Math.Min(to[i], left[i]);
        foreach (var part in tile.Parts)
            if (old.IsOriginal && IsOwn(paint, part.Source))
            {
                part.Weight.Read(weight.Span);
                TileBytes.Add(to, weight.Span);
            }
    }

    private static bool AnyIn(ReadOnlySpan<byte> share, int x, int y)
    {
        for (int line = 0; line < Square; line++)
            if (share.Slice((y * Square + line) * Size + x * Square, Square).ContainsAnyExcept((byte)0))
                return true;
        return false;
    }

    /// <summary>How strongly each pixel of a tile is filled. Gives false if it isn't filled at all.</summary>
    /// <param name="soft">The edge goes over from square to square.</param>
    private static bool Cover(FillSquares filled, GroundStamp under, int column, int row, bool soft, int strength, Span<byte> to)
    {
        var (columns, rows) = SquaresOf(under);
        int most = TileEdits.MostOf(strength);
        // the squares of the tile and one around them
        const int wide = InTile + 2;
        Span<float> strengths = stackalloc float[wide * wide];
        for (int i = 0; i < strengths.Length; i++)
        {
            int x = Math.Clamp(column * InTile + i % wide - 1, 0, columns - 1), y = Math.Clamp(row * InTile + i / wide - 1, 0, rows - 1);
            if (soft)
                strengths[i] = filled.ShareAround(x, y);
            else
                strengths[i] = filled.IsInside(x, y) ? 1 : 0;
        }
        if (!strengths.ContainsAnyExcept(0f))
            return false;
        if (!strengths.ContainsAnyExcept(1f))
        {
            to.Fill((byte)most);
            ClearBeyond(under, column, row, to);
            return true;
        }
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (soft)
                    to[y * Size + x] = (byte)(PaintStroke.Smooth(Between(strengths, x, y)) * most + 0.5);
                else
                    to[y * Size + x] = (byte)(strengths[(y / Square + 1) * wide + x / Square + 1] * most);
        ClearBeyond(under, column, row, to);
        return true;

        // at a pixel of the tile, from the middles of the four squares around it
        static float Between(ReadOnlySpan<float> strengths, int x, int y)
        {
            float across = (x + 0.5f) / Square + 0.5f, down = (y + 0.5f) / Square + 0.5f;
            int left = (int)across, top = (int)down, at = top * wide + left;
            (across, down) = (across - left, down - top);
            float upper = strengths[at] * (1 - across) + strengths[at + 1] * across;
            float lower = strengths[at + wide] * (1 - across) + strengths[at + wide + 1] * across;
            return upper * (1 - down) + lower * down;
        }
    }

    private static void ClearBeyond(GroundStamp under, int column, int row, Span<byte> cover)
    {
        var on = PaintTiles.Part(under, PaintTiles.Everywhere, column, row);
        for (int y = 0; on.Right < Size && y < on.Bottom; y++)
            cover[(y * Size + on.Right)..((y + 1) * Size)].Clear();
        cover[(on.Bottom * Size)..].Clear();
    }
}
