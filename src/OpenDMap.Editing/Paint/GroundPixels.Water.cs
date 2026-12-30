using System.Buffers;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The water: what is painted, and what the original has.</summary>
public sealed partial class GroundPixels
{
    private readonly Lazy<MapWater?> water = new(() => Library.Try(() => MapWater.Of(ground, files, pictures)));
    private GroundPixels? whole, onlyLand, onlyWater;
    /// <summary>For a <see cref="Part"/>: what it has of the shores.</summary>
    private bool isWet;
    /// <summary>The tiles whose shores a <see cref="Part"/> shows without the rest of them.</summary>
    private HashSet<(int Column, int Row)> shoreTiles = [];

    /// <summary>What a <see cref="Part"/> was made from, or this itself.</summary>
    public GroundPixels Whole => whole ?? this;
    /// <summary>The water that is in the original ground, or null if it has none. Slow the first time.</summary>
    public MapWater? Water => water.Value;

    /// <summary>The ground without its own water, or only that.</summary>
    public GroundPixels Part(bool wet) => wet ? onlyWater ??= Only(true) : Water is null ? this : onlyLand ??= Only(false);

    private GroundPixels Only(bool wet)
    {
        var part = ground.Only(piece => Water is { } own && (own.Shores.Contains(piece) || own.Pieces.Contains(piece) == wet));
        var tiles = PiecesIn(new(0, 0, int.MaxValue, int.MaxValue)).Where(p => Water?.Shores.Contains(p.Piece) == true)
            .Select(p => (p.Place.Left / Size, p.Place.Top / Size));
        return new(files, pictures, part) { whole = this, isWet = wet, shoreTiles = [.. tiles] };
    }

    /// <summary>The picture of a piece on this tile isn't right for this <see cref="Part"/>, only <see cref="Tile"/> is.</summary>
    public bool HasShore(int column, int row) => shoreTiles.Contains((column, row));

    /// <summary>The mean colour of a water and its alpha, as 0xAARRGGBB.</summary>
    public uint ColourOf(PaintSource water) => water.Tint != 0 ? water.Tint
        : (water.Paths is [var first, ..] ? pictures.MeanOf(first) : null) ?? WaterEdits.Flat.Tint;

    /// <summary>
    /// How much of each pixel is the original's own water, in an area that may reach beyond it. False if there is none.
    /// </summary>
    internal bool OwnWater(int left, int top, int width, int height, Span<byte> shares)
    {
        if (Water is not { } water || !PiecesIn(new(left, top, left + width, top + height)).Any(p =>
            water.Pieces.Contains(p.Piece) || water.Shores.Contains(p.Piece)))
            return false;
        using var colours = new RentedBytes(width * height * 4);
        var target = new Target(left, top, width, height, 0, colours.Span);
        Original(own, target);
        Shares(water, target, shares);
        return shares.ContainsAnyExcept((byte)0);
    }

    private IEnumerable<(ushort Piece, PixelRect Place)> PiecesIn(PixelRect area)
    {
        if (ground.File is not PieceGround pieces)
            yield break;
        int size = ground.Stamp.PieceSize;
        for (int y = Math.Max(0, area.Top) / size; y < pieces.Rows && y * size < area.Bottom; y++)
            for (int x = Math.Max(0, area.Left) / size; x < pieces.Columns && x * size < area.Right; x++)
                yield return (pieces.Pieces[y * pieces.Columns + x], new(x * size, y * size, (x + 1) * size, (y + 1) * size));
    }

    /// <param name="of">Has the original already.</param>
    private void Shares(MapWater water, Target of, Span<byte> shares)
    {
        shares.Clear();
        foreach (var (piece, place) in PiecesIn(of.Place))
        {
            bool isShore = water.Shores.Contains(piece);
            if (!isShore && !water.Pieces.Contains(piece))
                continue;
            var (left, top, right, bottom) = of.On(place);
            for (int y = top; y < bottom; y++)
                for (int x = left; x < right; x++)
                    shares[y * of.Width + x] = isShore ? water.ShareAt(of.Pixels[(y * of.Width + x) * 4 + 3]) : (byte)255;
        }
    }

    /// <summary>Leaves of each shore only the land or only the water.</summary>
    private void Separate(MapWater water, Target target)
    {
        using var rented = new RentedBytes(target.Width * target.Height);
        var shares = rented.Span;
        Shares(water, target, shares);
        for (int i = 0; i < shares.Length; i++)
        {
            ref byte alpha = ref target.Pixels[i * 4 + 3];
            alpha = (byte)(alpha * (isWet ? shares[i] : 255 - shares[i]) / 255);
        }
    }

    /// <param name="target">Has the ground already.</param>
    private void LayWater(GroundPaint water, PaintTile tile, Target target)
    {
        int count = target.Width * target.Height;
        using var colours = new RentedBytes(count * 4);
        using var weight = new RentedBytes(Count);
        using var land = new RentedBytes(count);
        land.Span.Fill(255);
        int[] sums = ArrayPool<int>.Shared.Rent(count * 4);
        sums.AsSpan(0, count * 4).Clear();
        var layer = new Target(target.Left, target.Top, target.Width, target.Height, target.Halves, colours.Span);
        foreach (var part in tile.Parts)
        {
            part.Weight.Read(weight.Span);
            Means(weight.Span, target.Halves);
            TileBytes.Subtract(land.Span, weight.Span);
            WaterPixels.Draw(pictures, water.Sources[part.Source], layer);
            Add(colours.Span, weight.Span[..count], sums);
        }
        Add(target.Pixels, land.Span, sums);
        Divide(sums.AsSpan(0, count * 4), target.Pixels);
        ArrayPool<int>.Shared.Return(sums);
    }

    /// <summary>Shores are pieces of their own, which hold land and water.</summary>
    private bool IsClearHere(int x, int y) => MapWater.IsClear(AlphaHere(null, x, y));

    /// <summary>What is behind the ground is most of what shows at this pixel of it.</summary>
    internal bool IsHole(GroundPaint? paint, double x, double y) =>
        PaintFill.Contains(ground.Stamp, x, y) && AlphaHere(paint, (int)x, (int)y) < 128;

    private byte AlphaHere(GroundPaint? paint, int x, int y)
    {
        byte[] tile = new byte[Count * 4];
        Tile(paint, x / Size, y / Size, tile);
        return tile[AlphaAt(x, y)];
    }
}
