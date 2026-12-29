using System.Buffers;
using System.Collections.Concurrent;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// The one place that says how paint looks, for drawing and for writing. Blue, green, red, alpha; the colours are not multiplied by the
/// alpha. Any thread may use it.
/// </summary>
public sealed class GroundPixels(GameFiles files, PixelCache pictures, PaintBase ground)
{
    private const int Size = PaintPlane.Size, Count = PaintPlane.Count;
    /// <summary>
    /// Smaller tiles are made from this one: where two textures meet within one pixel, their shares can't be mixed right.
    /// </summary>
    private const int MostHalves = 4;

    private sealed class Ground(GroundFile file, int size, GameFiles files)
    {
        private readonly ConcurrentDictionary<int, string?> paths = new();
        public GroundFile File => file;
        public int PieceSize => size;

        /// <summary>The first picture of a piece or a texture; null if the table has none.</summary>
        public string? PathOf(int number) => paths.GetOrAdd(number, n => file switch
        {
            PieceGround pieces => files.Frames(pieces.Ani.Value, $"Puzzle{n}"),
            PaintedGround painted when n < painted.Textures.Count => files.Frames(painted.Textures[n].Ani, painted.Textures[n].Key),
            _ => null,
        } is [var first, ..] ? first : null);
    }

    private readonly Ground own = new(ground.File, ground.Stamp.PieceSize, files);
    private readonly ConcurrentDictionary<string, Ground?> others = new();
    private readonly StretchedPictures stretched = new(files, pictures);
    private readonly Lazy<MapWater?> water = new(() => Library.Try(() => MapWater.Of(ground, files, pictures)));
    private GroundPixels? whole, onlyLand, onlyWater;

    public GameFiles Files => files;
    public PaintBase Base => ground;
    /// <summary>What a <see cref="Part"/> was made from, or this itself.</summary>
    public GroundPixels Whole => whole ?? this;
    /// <summary>The water that is in the original ground, or null if it has none. Slow the first time.</summary>
    public MapWater? Water => water.Value;

    /// <summary>
    /// The ground without its own water, or only that. Shores count as land, since they are pieces that hold both.
    /// </summary>
    public GroundPixels Part(bool wet) => wet ? onlyWater ??= Only(true) : Water is null ? this : onlyLand ??= Only(false);

    private GroundPixels Only(bool wet) =>
        new(files, pictures, ground.Only(piece => Water?.Pieces.Contains(piece) == true == wet)) { whole = this };

    /// <summary>The mean colour of a water and its alpha, as 0xAARRGGBB.</summary>
    public uint ColourOf(PaintSource water) => water.Tint != 0 ? water.Tint
        : water.Paths is [var first, ..] && pictures.Get(first) is { } picture ? PictureMix.MeanOf(picture) : WaterEdits.Flat.Tint;

    /// <summary>The alpha of the original in an area, which may reach beyond it.</summary>
    internal void OriginalAlpha(int left, int top, int width, int height, Span<byte> to)
    {
        using var colours = new RentedBytes(width * height * 4);
        Original(own, new(left, top, width, height, 0, colours.Span));
        for (int i = 0; i < width * height; i++)
            to[i] = colours.Span[i * 4 + 3];
    }

    /// <summary>Goes up when a picture is left out only because another program has it open.</summary>
    public int Held => pictures.Held;

    /// <summary>Where the alpha of a ground pixel is in its tile.</summary>
    internal static int AlphaAt(int x, int y) => (y % Size * Size + x % Size) * 4 + 3;

    /// <summary>Paint of a ground of another size isn't shown.</summary>
    /// <param name="to">256 x 256 x 4 bytes, or for a smaller tile as many as it has.</param>
    /// <param name="halves">At most 6. Such a tile is mixed from small pictures: for the screen, not for files.</param>
    public void Tile(GroundPaint? paint, int column, int row, Span<byte> to, int halves = 0)
    {
        if (halves > MostHalves)
        {
            byte[] larger = new byte[Count * 4 >> 2 * MostHalves];
            Tile(paint, column, row, larger, MostHalves);
            PictureReader.Halved(new(Size >> MostHalves, Size >> MostHalves, larger), halves - MostHalves).Pixels.CopyTo(to);
            return;
        }
        int side = Size >> halves;
        var target = new Target(column * Size, row * Size, side, side, halves, to[..(side * side * 4)]);
        if (paint?.Under.Fits(ground.Stamp) == false)
            paint = null;
        var wet = paint?.Water?.Tile(column, row)?.Parts[0].Weight;
        if (!ReferenceEquals(wet, PaintPlane.Full))
            DrawGround(paint, column, row, target);
        if (wet is not null)
            LayWater(paint!.Water!.Sources[0], wet, target);
    }

    private void DrawGround(GroundPaint? paint, int column, int row, Target target)
    {
        if (paint?.Tile(column, row) is not { } tile)
            Below(paint, column, row, target);
        else if (tile.Parts is [var only] && ReferenceEquals(only.Weight, PaintPlane.Full))
            Show(paint.Sources[only.Source], target);
        else
            Mix(paint, tile, column, row, target);
    }

    /// <param name="target">Has the ground already.</param>
    private void LayWater(PaintSource water, PaintPlane plane, Target target)
    {
        if (ReferenceEquals(plane, PaintPlane.Full))
        {
            WaterPixels.Draw(pictures, water, target);
            return;
        }
        int count = target.Width * target.Height;
        using var colours = new RentedBytes(count * 4);
        using var weight = new RentedBytes(Count);
        plane.Read(weight.Span);
        Means(weight.Span, target.Halves);
        WaterPixels.Draw(pictures, water, new(target.Left, target.Top, target.Width, target.Height, target.Halves, colours.Span));
        int[] sums = ArrayPool<int>.Shared.Rent(count * 4);
        sums.AsSpan(0, count * 4).Clear();
        var share = weight.Span[..count];
        Add(colours.Span, share, sums);
        foreach (ref byte one in share)
            one = (byte)(255 - one);
        Add(target.Pixels, share, sums);
        Divide(sums.AsSpan(0, count * 4), target.Pixels);
        ArrayPool<int>.Shared.Return(sums);
    }

    private void Mix(GroundPaint paint, PaintTile tile, int column, int row, Target target)
    {
        int count = target.Width * target.Height;
        using var colours = new RentedBytes(count * 4);
        using var weight = new RentedBytes(Count);
        using var rest = new RentedBytes(count);
        int[] rented = ArrayPool<int>.Shared.Rent(count * 4);
        var sums = rented.AsSpan(0, count * 4);
        sums.Clear();
        rest.Span.Fill(255);
        var layer = new Target(target.Left, target.Top, target.Width, target.Height, target.Halves, colours.Span);
        foreach (var part in tile.Parts)
        {
            part.Weight.Read(weight.Span);
            Means(weight.Span, target.Halves);
            TileBytes.Subtract(rest.Span, weight.Span);
            if (paint.Sources[part.Source].Kind == PaintKind.Empty)
                continue;
            Show(paint.Sources[part.Source], layer);
            Add(colours.Span, weight.Span[..count], sums);
        }
        if (rest.Span.ContainsAnyExcept((byte)0))
        {
            Below(paint, column, row, layer);
            Add(colours.Span, rest.Span, sums);
        }
        Divide(sums, target.Pixels);
        ArrayPool<int>.Shared.Return(rented);
    }

    /// <summary>Colours times alpha times weight are added up, and alpha times weight.</summary>
    private static void Add(ReadOnlySpan<byte> colours, ReadOnlySpan<byte> weight, Span<int> sums)
    {
        for (int i = 0, at = 0; i < weight.Length; i++, at += 4)
        {
            if (weight[i] == 0)
                continue;
            int alpha = weight[i] * colours[at + 3];
            if (alpha == 0)
                continue;
            sums[at] += alpha * colours[at];
            sums[at + 1] += alpha * colours[at + 1];
            sums[at + 2] += alpha * colours[at + 2];
            sums[at + 3] += alpha;
        }
    }

    private static void Divide(ReadOnlySpan<int> sums, Span<byte> to)
    {
        for (int i = 0; i < sums.Length; i += 4)
        {
            int alpha = sums[i + 3];
            if (alpha == 0)
            {
                to.Slice(i, 4).Clear();
                continue;
            }
            to[i] = (byte)((sums[i] + alpha / 2) / alpha);
            to[i + 1] = (byte)((sums[i + 1] + alpha / 2) / alpha);
            to[i + 2] = (byte)((sums[i + 2] + alpha / 2) / alpha);
            to[i + 3] = (byte)((alpha + 127) / 255);
        }
    }

    /// <summary>In place. Rounded down, so that all weights of a pixel together are never more than 255.</summary>
    private static void Means(Span<byte> weight, int halves)
    {
        if (halves == 0)
            return;
        int step = 1 << halves, side = Size >> halves;
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int sum = 0;
                for (int line = 0; line < step; line++)
                    foreach (byte one in weight.Slice(((y << halves) + line) * Size + (x << halves), step))
                        sum += one;
                weight[y * side + x] = (byte)(sum >> 2 * halves);
            }
    }

    private void Below(GroundPaint? paint, int column, int row, Target to)
    {
        if (own.File is not PaintedGround blended || paint is null || !CornerPaint.Any(paint, column, row))
        {
            Original(own, to);
            return;
        }
        to.Pixels.Clear();
        // the numbers of painted textures follow those of the original
        int first = blended.Textures.Count, halves = to.Halves;
        var parts = CornerPaint.Block(blended.Blocks[row * blended.Columns + column], paint, column, row,
            source => checked((ushort)(first + source)));
        PictureMix.Blend(parts, PictureOf, column, row, to);

        Decoded PictureOf(int number)
        {
            if (number < first)
                return OriginalPicture(own, number, halves);
            var painted = pictures.Find(paint.Sources[number - first].Paths[0], halves);
            return painted.Picture is null ? Decoded.Magenta : painted;
        }
    }

    private Decoded OriginalPicture(Ground of, int number, int halves) =>
        of.PathOf(number) is { } path ? pictures.Find(path, halves) : default;

    private void Show(PaintSource source, Target to)
    {
        switch (source.Kind)
        {
            case PaintKind.Texture:
                RepeatedTextures.Draw(pictures, source.Paths, to);
                for (int i = 3; i < to.Pixels.Length; i += 4)
                    to.Pixels[i] = 255;
                break;
            case PaintKind.Picture:
                stretched.Draw(source, to);
                var (left, top, right, bottom) = to.On(source.Place);
                for (int y = top; y < bottom; y++)
                    for (int x = left; x < right; x++)
                        to.Pixels[(y * to.Width + x) * 4 + 3] = 255; // its own alpha went into the weights
                break;
            case PaintKind.Ground when GroundOf(source) is { } other:
                // in small it lies at the nearest whole pixel
                Original(other, new(Nearest(to.Left + source.X, to.Halves), Nearest(to.Top + source.Y, to.Halves), to.Width, to.Height,
                    to.Halves, to.Pixels));
                break;
            case PaintKind.Ground:
                RepeatedTextures.FillMagenta(to.Pixels);
                break;
            case PaintKind.Water:
                WaterPixels.Draw(pictures, source, to);
                break;
            default:
                to.Pixels.Clear();
                break;
        }

        static int Nearest(int at, int halves) => at + (1 << halves) / 2 >> halves << halves;
    }

    private Ground? GroundOf(PaintSource source)
    {
        string key = GameText.PathKey(source.Paths[0]);
        if (key == GameText.PathKey(ground.Stamp.Path))
            return own;
        if (others.TryGetValue(key, out var known))
            return known;
        try
        {
            // only what was read is remembered: one that isn't there may still come
            return files.ReadGround(key) is { } file ? others[key] = new(file, file is PaintedGround ? Size : source.Width, files) : null;
        }
        catch (GameFileException)
        {
            return others[key] = null;
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return null;
        }
    }

    /// <summary>A ground without any paint, from anywhere on it or beside it.</summary>
    private void Original(Ground of, Target to)
    {
        to.Pixels.Clear();
        int size = of.PieceSize;
        var all = to.Place;
        for (int y = Math.Max(0, all.Top) / size; y < of.File.Rows && y * size < all.Bottom; y++)
            for (int x = Math.Max(0, all.Left) / size; x < of.File.Columns && x * size < all.Right; x++)
                if (of.File is PaintedGround blended)
                    DrawBlock(blended.Blocks[y * blended.Columns + x], of, x, y, to);
                else if (PieceAt(of, x, y, to.Halves) is { } picture)
                    PictureMix.Scale(picture, new(0, 0, picture.Width, picture.Height),
                        new(x * size, y * size, (x + 1) * size, (y + 1) * size), (picture.Width, picture.Height), to);
    }

    private void DrawBlock(PaintedPart[] parts, Ground of, int column, int row, Target to)
    {
        int halves = to.Halves;
        PictureMix.Blend(parts, number => OriginalPicture(of, number, halves), column, row, to);
    }

    /// <summary>The picture of a piece in the size that is needed, or a little larger.</summary>
    private Picture? PieceAt(Ground of, int column, int row, int halves)
    {
        ushort piece = ((PieceGround)of.File).Pieces[row * of.File.Columns + column];
        if (piece == PieceGround.Empty || of.PathOf(piece) is not { } path)
            return null;
        var known = pictures.Find(path, halves);
        if (halves == 0 || known.Picture is null)
            return known.Picture;
        int fitting = StretchedPictures.HalvesFor(known.Width, known.Height, of.PieceSize, of.PieceSize, halves);
        return fitting == halves ? known.Picture : pictures.Find(path, fitting).Picture;
    }

    public void Alpha(PaintSource picture, int x, int y, int width, int height, Span<byte> to)
    {
        using var rented = new RentedBytes(width * height * 4);
        var colours = rented.Span;
        stretched.Draw(picture, new(x, y, width, height, 0, colours));
        for (int i = 0; i < width * height; i++)
            to[i] = colours[i * 4 + 3];
    }

    /// <summary>
    /// Takes away from a tile's cover where the source has nothing to show, which would make a hole. A ground's own holes are copied like
    /// the rest of it.
    /// </summary>
    internal void Limit(PaintSource source, int column, int row, Span<byte> cover)
    {
        if (source.Kind == PaintKind.Picture)
        {
            using var rented = new RentedBytes(Count);
            var seen = rented.Span;
            Alpha(source, column * Size, row * Size, Size, Size, seen);
            for (int i = 0; i < Count; i++)
                cover[i] = (byte)((cover[i] * seen[i] + 127) / 255);
        }
        else if (source.Kind == PaintKind.Ground && GroundOf(source) is { } other)
        {
            var on = PaintTiles.Part(column, row,
                new(-source.X, -source.Y, other.File.Columns * other.PieceSize - source.X, other.File.Rows * other.PieceSize - source.Y));
            for (int y = 0; y < Size; y++)
                if (y < on.Top || y >= on.Bottom)
                    cover.Slice(y * Size, Size).Clear();
                else
                {
                    cover.Slice(y * Size, on.Left).Clear();
                    cover[(y * Size + on.Right)..((y + 1) * Size)].Clear();
                }
        }
    }

    /// <summary>
    /// What shows at this ground pixel most: the water, a source of the paint, the original's own water, or on a blended ground the texture
    /// on top. Null for the original where it has none of these.
    /// </summary>
    public PaintSource? At(GroundPaint? paint, double x, double y)
    {
        var under = ground.Stamp;
        if (!PaintFill.Contains(under, x, y))
            return null;
        paint = paint?.Under.Fits(under) == true ? paint : GroundPaint.None(under);
        if (WaterEdits.IsWet(paint, x, y))
            return paint.Water!.Sources[0];
        var (source, corner) = PaintFill.Strongest(paint, (int)x, (int)y);
        if (source >= 0 && !PaintFill.IsOwn(paint, source))
            return paint.Sources[source];
        if (corner >= GroundPaint.FirstSource)
            return paint.Sources[corner - GroundPaint.FirstSource];
        if (corner == GroundPaint.HoleCorner)
            return PaintSource.Hole;
        if (ground.File is not PaintedGround blended)
            return IsClearHere((int)x, (int)y) ? Water?.Look : null;
        int top = PaintFill.TopTexture(blended, (int)Math.Round(x * 4 / Size), (int)Math.Round(y * 4 / Size));
        if (top < 0)
            return PaintSource.Hole;
        return own.PathOf(top) is { } path ? new(PaintKind.Texture, [path]) : null;
    }

    /// <summary>Shores are pieces of their own, which hold land and water.</summary>
    private bool IsClearHere(int x, int y)
    {
        byte[] tile = new byte[Count * 4];
        Tile(null, x / Size, y / Size, tile);
        return MapWater.IsClear(tile[AlphaAt(x, y)]);
    }

    /// <summary>A picture of it isn't there or is damaged; it is drawn magenta.</summary>
    public bool Missing(PaintSource source) =>
        source.Kind == PaintKind.Ground ? GroundOf(source) is null : source.Paths.Any(stretched.IsMissing);

    /// <summary>
    /// Also the lowest bits look random for places beside each other: families often have 2, 4 or 8 pictures, and any order would be seen.
    /// </summary>
    internal static uint Hash(int column, int row)
    {
        // two of the primes of the spatial hash by Teschner and others, 2003, then the last step of MurmurHash3
        uint hash = (uint)column * 73856093 ^ (uint)row * 19349663;
        hash = (hash ^ hash >> 16) * 0x85EBCA6B;
        hash = (hash ^ hash >> 13) * 0xC2B2AE35;
        return hash ^ hash >> 16;
    }
}
