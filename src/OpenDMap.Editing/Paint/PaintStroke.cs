using System.Collections.Concurrent;

namespace OpenDMap.Editing;

/// <summary>
/// One stroke of the brush. A <paramref name="source"/> of -1 is the original. <paramref name="soft"/> and <paramref name="strength"/> in
/// percent. With <paramref name="corners"/> it sets corners of a blended ground, with <paramref name="squares"/> it paints whole squares
/// without a soft edge.
/// </summary>
/// <remarks>Going over a place twice doesn't add up: a mask for each tile keeps the strongest cover so far, and every answer is made from
/// the paint before the stroke.</remarks>
public sealed class PaintStroke(GroundPaint before, GroundPixels pixels, int source, double widthPixels, int soft, int strength,
    bool corners, bool squares = false, int rimSource = -1, double rimPixels = 0, bool hardOuter = false,
    bool organic = false, bool hardOnlyOverSky = false)
{
    private const int Size = PaintPlane.Size;

    /// <summary>Up and down count double: the brush is twice as wide as high, as the ground is seen from the side.</summary>
    private const int Flat = MapGeometry.CellWidth / MapGeometry.CellHeight;

    private sealed class Mask(bool withOuter, bool withSkyBrink)
    {
        public readonly byte[] Cover = new byte[PaintPlane.Count];
        public readonly byte[]? OuterCover = withOuter ? new byte[PaintPlane.Count] : null;
        public readonly byte[]? SoftOuterCover = withSkyBrink ? new byte[PaintPlane.Count] : null;
        public readonly byte[]? SkyInnerCover = withSkyBrink && withOuter ? new byte[PaintPlane.Count] : null;
        /// <summary>It can't grow any more.</summary>
        public bool Full;
    }

    private readonly bool onCorners = corners && CornerPaint.Takes(before, source);
    private readonly bool isHoleSource = source >= 0 && before.Sources[source].Kind == PaintKind.Empty;
    private readonly bool hasRim = !(corners && CornerPaint.Takes(before, source)) && rimSource >= 0 && rimSource != source && rimPixels > 0;
    private readonly bool splitSkyLand = hardOuter && hardOnlyOverSky && !squares && !(corners && CornerPaint.Takes(before, source))
        && !(source >= 0 && before.Sources[source].Kind == PaintKind.Empty);
    private readonly double radius = widthPixels / 2;
    // Carving a Hole with hardOuter must cut a crisp brink (not a 50% translucent blue sky halo!)
    private readonly double core = !(corners && CornerPaint.Takes(before, source)) && hardOuter
        && (!(rimSource >= 0 && rimSource != source && rimPixels > 0) || (source >= 0 && before.Sources[source].Kind == PaintKind.Empty))
        ? Math.Max(0, widthPixels / 2 - 1.8)
        : (rimSource >= 0 && rimSource != source && rimPixels > 0)
            ? Math.Max(0, widthPixels / 2 - Math.Min(widthPixels / 2 * Math.Clamp(soft, 0, 100) / 100.0, rimPixels * 0.85))
            : widthPixels / 2 * (1 - Math.Clamp(soft, 0, 100) / 100.0);
    // Over empty sky (or around a carved Hole chasm), keep only a tight ~6px rocky turf lip on top instead of a wide flat dirt ring
    private readonly double skyInnerCore = Math.Max(0, widthPixels / 2 - 9.0);
    private readonly double skyBrinkRadius = widthPixels / 2 + 6.0;
    private readonly double skyBrinkCore = Math.Max(0, widthPixels / 2 + 4.2);
    private readonly double softNoRimCore = widthPixels / 2 * (1 - Math.Max(45, Math.Clamp(soft, 0, 100)) / 100.0);
    private readonly double outerRadius = (source >= 0 && before.Sources[source].Kind == PaintKind.Empty && hardOuter)
        ? widthPixels / 2 + Math.Min(Math.Max(0, rimPixels), 8.0)
        : widthPixels / 2 + Math.Max(0, rimPixels);
    private readonly double outerCore = (source >= 0 && before.Sources[source].Kind == PaintKind.Empty && hardOuter)
        ? Math.Max(0, widthPixels / 2 + Math.Min(Math.Max(0, rimPixels), 8.0) - 5.0)
        : hardOuter
            ? Math.Max(0, widthPixels / 2 + Math.Max(0, rimPixels) - 1.8)
            : Math.Max(0, widthPixels / 2 + Math.Max(0, rimPixels) - Math.Max(2.0, Math.Max(rimPixels * 0.65, widthPixels / 2 * Math.Clamp(soft, 0, 100) / 100.0)));
    private readonly double softOuterCore = Math.Max(0, widthPixels / 2 + Math.Max(0, rimPixels) - Math.Max(6.0, rimPixels * 0.72));
    private readonly double innerJitter = organic && !squares ? Math.Clamp((rimPixels > 0 ? rimPixels : widthPixels * 0.22) * 0.30, 3.0, 18.0) : 0;
    private readonly double outerJitter = organic && !squares ? Math.Clamp((rimPixels > 0 ? rimPixels : widthPixels * 0.22) * 0.36, 4.0, 22.0) : 0;
    private readonly int most = TileEdits.MostOf(strength);
    private readonly ConcurrentDictionary<(int, int), Mask> masks = new();
    private readonly HashSet<int> set = [];
    private readonly (GroundPaint Paint, int Own) original = source < 0 ? PaintEdits.WithOriginal(before) : (before, -1);
    private GroundPaint? now;
    private (double X, double Y)? last;

    public GroundPaint? CurrentPaint => now;
    public PixelRect? TouchedBox { get; private set; }

    /// <summary>From 0 at 0 to 1 at 1, slowly at both ends.</summary>
    internal static double Smooth(double t)
    {
        if (t >= 1)
            return 1;
        return t <= 0 ? 0 : t * t * (3 - 2 * t);
    }

    /// <summary>To this ground pixel; the first call is the press. Gives the whole paint as it is now.</summary>
    public GroundPaint To(double x, double y)
    {
        var from = last ?? (x, y);
        last = (x, y);
        return Segment(from, (x, y));
    }

    /// <summary>Paints one explicit segment without altering <see cref="last"/>, allowing mirrored multi-cursor strokes on one mask.</summary>
    public GroundPaint Segment((double X, double Y) from, (double X, double Y) to)
    {
        var (x, y) = to;
        if (onCorners)
        {
            var corners = CornerPaint.Under(pixels.Base, from, x, y, widthPixels).Select(c => c.X + c.Y * before.CornerColumns);
            return now = CornerPaint.Paint(before, now ?? before, corners, set, source);
        }
        var box = BoxOf(from, (x, y));
        TouchedBox = TouchedBox is { } prevBox
            ? new(Math.Min(prevBox.Left, box.Left), Math.Min(prevBox.Top, box.Top), Math.Max(prevBox.Right, box.Right), Math.Max(prevBox.Bottom, box.Bottom))
            : box;
        double reachRadius = (hasRim ? outerRadius : radius) + Math.Max(innerJitter, outerJitter);
        // a long line leaves most tiles of its box alone
        double reach = Math.Sqrt(Size * Size / 4.0 * (1 + Flat * Flat)) + reachRadius; // the middles of its squares are in the tile too
        var next = PaintTiles.Change(now ?? original.Paint, box, (column, row, tile) =>
        {
            if (Away((column + 0.5) * Size, (row + 0.5) * Size, from, (x, y)) > reach)
                return tile;
            var mask = masks.GetOrAdd((column, row), _ => new(hasRim, splitSkyLand));
            bool grown = Grow(mask, PaintTiles.Part(before.Under, box, column, row), column * Size, row * Size, from, (x, y));
            return grown ? Painted(mask, column, row) : tile;
        }, default);
        if (ReferenceEquals(next, original.Paint))
            return before;
        return now = next;
    }

    private PixelRect BoxOf((double X, double Y) from, (double X, double Y) to)
    {
        double reachRadius = (hasRim ? outerRadius : radius) + Math.Max(innerJitter, outerJitter);
        double over = squares ? GroundColours.Square : 0;
        double left = Math.Min(from.X, to.X) - reachRadius - over, right = Math.Max(from.X, to.X) + reachRadius + over;
        double top = Math.Min(from.Y, to.Y) - reachRadius / Flat - over, bottom = Math.Max(from.Y, to.Y) + reachRadius / Flat + over;
        return new((int)Math.Floor(Math.Max(-1, left)), (int)Math.Floor(Math.Max(-1, top)),
            (int)Math.Ceiling(Math.Clamp(right, 0, before.Columns * Size)), (int)Math.Ceiling(Math.Clamp(bottom, 0, before.Rows * Size)));
    }

    private PaintTile? Painted(Mask mask, int column, int row)
    {
        var tile = before.Tile(column, row);
        byte[]? skyArr = splitSkyLand ? System.Buffers.ArrayPool<byte>.Shared.Rent(PaintPlane.Count) : null;
        try
        {
            var skySpan = skyArr is not null ? skyArr.AsSpan(0, PaintPlane.Count) : default;
            if (splitSkyLand)
                ComputeSkyShare(tile, column, row, skySpan);

            if (hasRim)
            {
                using var innerBuf = new RentedBytes(PaintPlane.Count);
                using var outerBuf = new RentedBytes(PaintPlane.Count);
                if (splitSkyLand && mask.SkyInnerCover is { } skyIn && mask.SoftOuterCover is { } softOut)
                {
                    MixSkyAndLandOuter(skyIn, mask.Cover, default, skySpan, innerBuf.Span);
                    MixSkyAndLandOuter(mask.OuterCover!, softOut, innerBuf.Span, skySpan, outerBuf.Span);
                }
                else
                {
                    mask.Cover.CopyTo(innerBuf.Span);
                    mask.OuterCover!.CopyTo(outerBuf.Span);
                }
                if (source >= 0)
                    pixels.Limit(before.Sources[source], column, row, innerBuf.Span);
                pixels.Limit(before.Sources[rimSource], column, row, outerBuf.Span);
                int innerId = source < 0 && original.Own >= 0 && CornerPaint.Any(before, column, row) ? original.Own : source;
                return TileEdits.PutWithRim(tile, innerId, innerBuf.Span, rimSource, outerBuf.Span);
            }
            if (source < 0)
                return TileEdits.Put(tile, original.Own >= 0 && CornerPaint.Any(before, column, row) ? original.Own : -1, mask.Cover);
            using var cover = new RentedBytes(PaintPlane.Count);
            if (splitSkyLand && mask.SoftOuterCover is { } softCover)
                MixSkyAndLandOuter(mask.Cover, softCover, default, skySpan, cover.Span);
            else
                mask.Cover.CopyTo(cover.Span);
            pixels.Limit(before.Sources[source], column, row, cover.Span);
            return TileEdits.Put(tile, source, cover.Span);
        }
        finally
        {
            if (skyArr is not null)
                System.Buffers.ArrayPool<byte>.Shared.Return(skyArr);
        }
    }

    /// <summary>0..255 share of empty sky/hole at each pixel of <paramref name="tile"/> before this stroke.</summary>
    private void ComputeSkyShare(PaintTile? tile, int column, int row, Span<byte> sky)
    {
        bool baseSolid = true;
        if (pixels.Base.File is Formats.PieceGround pg)
        {
            int pSize = Math.Max(1, pixels.Base.Stamp.PieceSize);
            int pc = column * Size / pSize, pr = row * Size / pSize;
            baseSolid = pc >= 0 && pc < pg.Columns && pr >= 0 && pr < pg.Rows && pg.Pieces[pr * pg.Columns + pc] != Formats.PieceGround.Empty;
        }
        if (tile is null)
        {
            sky.Fill(baseSolid ? (byte)0 : (byte)255);
            return;
        }
        sky.Clear();
        using var rest = new RentedBytes(PaintPlane.Count);
        using var tmp = new RentedBytes(PaintPlane.Count);
        rest.Span.Fill(255);
        foreach (var part in tile.Parts)
        {
            part.Weight.Read(tmp.Span);
            TileBytes.Subtract(rest.Span, tmp.Span);
            if (before.Sources[part.Source].Kind == PaintKind.Empty || before.Sources[part.Source].IsCliff)
                TileBytes.Add(sky, tmp.Span);
        }
        if (!baseSolid)
            TileBytes.Add(sky, rest.Span);
    }

    private static void MixSkyAndLandOuter(ReadOnlySpan<byte> hardCov, ReadOnlySpan<byte> softCov, ReadOnlySpan<byte> minFloor,
        ReadOnlySpan<byte> skyShare, Span<byte> dest)
    {
        for (int i = 0; i < PaintPlane.Count; i++)
        {
            int s = skyShare[i];
            int mixed = (hardCov[i] * s + softCov[i] * (255 - s) + 127) / 255;
            if (!minFloor.IsEmpty && mixed < minFloor[i])
                mixed = minFloor[i];
            dest[i] = (byte)mixed;
        }
    }

    /// <summary>The square of this pixel has its middle under the brush.</summary>
    private static bool Takes(double x, double y, (double X, double Y) from, (double X, double Y) to, double radius) =>
        Away(GroundColours.MiddleOf(x), GroundColours.MiddleOf(y), from, to) <= radius;

    /// <summary>What a click there paints, from top to bottom.</summary>
    internal static IEnumerable<SquareRow> SquaresUnder(double x, double y, double widthPixels)
    {
        const int side = GroundColours.Square;
        double radius = widthPixels / 2;
        int first = (int)Math.Floor((x - radius) / side) * side, last = (int)Math.Ceiling((x + radius) / side) * side;
        for (int top = (int)Math.Floor((y - radius / Flat) / side) * side; top < y + radius / Flat; top += side)
        {
            int left = first, right = last;
            while (left < right && !Takes(left, top, (x, y), (x, y), radius))
                left += side;
            while (right > left && !Takes(right - side, top, (x, y), (x, y), radius))
                right -= side;
            if (left < right)
                yield return new(left, top, right);
        }
    }

    /// <summary>How far a pixel is from the line, up and down counted double.</summary>
    internal static double Away(double x, double y, (double X, double Y) from, (double X, double Y) to)
    {
        double wide = to.X - from.X, high = (to.Y - from.Y) * Flat, length = wide * wide + high * high;
        x -= from.X;
        y = (y - from.Y) * Flat;
        double along = length == 0 ? 0 : Math.Clamp((x * wide + y * high) / length, 0, 1);
        x -= along * wide;
        y -= along * high;
        return Math.Sqrt(x * x + y * y);
    }

    /// <param name="part">Where in the tile something can change.</param>
    private bool Grow(Mask mask, PixelRect part, int left, int top, (double X, double Y) from, (double X, double Y) to)
    {
        if (mask.Full)
            return false;
        bool grown = false;
        // where all four ends are full everything between them is (only safe without organic noise)
        bool same = innerJitter == 0 && outerJitter == 0 && !splitSkyLand
            && Cover(part.Left, part.Top) == most && Cover(part.Right - 1, part.Top) == most
            && Cover(part.Left, part.Bottom - 1) == most && Cover(part.Right - 1, part.Bottom - 1) == most;
        for (int y = part.Top; y < part.Bottom; y++)
        {
            var line = mask.Cover.AsSpan(y * Size, Size);
            var outerLine = mask.OuterCover is { } oc ? oc.AsSpan(y * Size, Size) : default;
            var softOuterLine = mask.SoftOuterCover is { } soc ? soc.AsSpan(y * Size, Size) : default;
            var skyInnerLine = mask.SkyInnerCover is { } sic ? sic.AsSpan(y * Size, Size) : default;
            for (int x = part.Left; x < part.Right; x++)
            {
                if (!hasRim)
                {
                    if (line[x] < most)
                    {
                        int cover = same ? most : Cover(x, y);
                        if (cover > line[x])
                        {
                            line[x] = (byte)cover;
                            grown = true;
                        }
                    }
                    if (splitSkyLand && softOuterLine[x] < most)
                    {
                        int sCov = SoftNoRimCoverAt(x, y);
                        if (sCov > softOuterLine[x])
                        {
                            softOuterLine[x] = (byte)sCov;
                            grown = true;
                        }
                    }
                }
                else
                {
                    if (line[x] < most)
                    {
                        int cover = same ? most : Cover(x, y);
                        if (cover > line[x])
                        {
                            line[x] = (byte)cover;
                            grown = true;
                        }
                    }
                    if (splitSkyLand)
                    {
                        if (skyInnerLine[x] < most)
                        {
                            int skIn = SkyInnerCoverAt(x, y);
                            if (skIn > skyInnerLine[x])
                            {
                                skyInnerLine[x] = (byte)skIn;
                                grown = true;
                            }
                        }
                        if (outerLine[x] < most)
                        {
                            int skBrink = SkyBrinkCoverAt(x, y);
                            if (skBrink < skyInnerLine[x])
                                skBrink = skyInnerLine[x];
                            if (skBrink > outerLine[x])
                            {
                                outerLine[x] = (byte)skBrink;
                                grown = true;
                            }
                        }
                        if (softOuterLine[x] < most)
                        {
                            int sOutCov = OuterCoverAt(x, y, softOuterCore);
                            if (sOutCov < line[x])
                                sOutCov = line[x];
                            if (sOutCov > softOuterLine[x])
                            {
                                softOuterLine[x] = (byte)sOutCov;
                                grown = true;
                            }
                        }
                    }
                    else if (outerLine[x] < most)
                    {
                        int outCov = same ? most : OuterCoverAt(x, y, outerCore);
                        if (outCov < line[x])
                            outCov = line[x];
                        if (outCov > outerLine[x])
                        {
                            outerLine[x] = (byte)outCov;
                            grown = true;
                        }
                    }
                }
            }
        }
        mask.Full = !splitSkyLand && !mask.Cover.AsSpan().ContainsAnyExcept((byte)most);
        return grown;

        // at least a pixel is soft, or the rim would be jagged
        int Cover(int x, int y)
        {
            if (squares)
                return Takes(left + x, top + y, from, to, radius) ? most : 0;
            double gx = left + x + 0.5, gy = top + y + 0.5;
            int nSeed = isHoleSource ? 53 : 17;
            double jit = isHoleSource ? outerJitter : innerJitter;
            double d = Away(gx, gy, from, to) + (jit > 0 ? EdgeNoise(gx, gy, nSeed) * jit : 0);
            return (int)(Smooth((radius - d) / Math.Max(1, radius - core)) * most + 0.5);
        }

        int SoftNoRimCoverAt(int x, int y)
        {
            double gx = left + x + 0.5, gy = top + y + 0.5;
            double d = Away(gx, gy, from, to) + (innerJitter > 0 ? EdgeNoise(gx, gy, 17) * innerJitter : 0);
            return (int)(Smooth((radius - d) / Math.Max(1, radius - softNoRimCore)) * most + 0.5);
        }

        int OuterCoverAt(int x, int y, double cCore)
        {
            if (squares)
                return Takes(left + x, top + y, from, to, outerRadius) ? most : 0;
            double gx = left + x + 0.5, gy = top + y + 0.5;
            double d = Away(gx, gy, from, to) + (outerJitter > 0 ? EdgeNoise(gx, gy, 53) * outerJitter : 0);
            return (int)(Smooth((outerRadius - d) / Math.Max(1, outerRadius - cCore)) * most + 0.5);
        }

        int SkyInnerCoverAt(int x, int y)
        {
            double gx = left + x + 0.5, gy = top + y + 0.5;
            double d = Away(gx, gy, from, to) + (outerJitter > 0 ? EdgeNoise(gx, gy, 53) * outerJitter : 0);
            return (int)(Smooth((radius - d) / Math.Max(1, radius - skyInnerCore)) * most + 0.5);
        }

        int SkyBrinkCoverAt(int x, int y)
        {
            double gx = left + x + 0.5, gy = top + y + 0.5;
            double d = Away(gx, gy, from, to) + (outerJitter > 0 ? EdgeNoise(gx, gy, 53) * outerJitter : 0);
            return (int)(Smooth((skyBrinkRadius - d) / Math.Max(1, skyBrinkRadius - skyBrinkCore)) * most + 0.5);
        }
    }

    /// <summary>Deterministic 3-octave world-space FBM value noise in [-1..+1] (isometric 2:1 aspect compensated).</summary>
    internal static double EdgeNoise(double gx, double gy, int seed)
    {
        double sy = gy * Flat;
        double n1 = ValueNoise(gx / 76.0, sy / 76.0, seed);
        double n2 = ValueNoise(gx / 26.0, sy / 26.0, seed + 101);
        double n3 = ValueNoise(gx / 9.0, sy / 9.0, seed + 211);
        return n1 * 0.56 + n2 * 0.30 + n3 * 0.14;
    }

    private static double ValueNoise(double x, double y, int seed)
    {
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        double fx = x - ix, fy = y - iy;
        double ux = fx * fx * (3 - 2 * fx), uy = fy * fy * (3 - 2 * fy);
        double a = Hash2D(ix, iy, seed), b = Hash2D(ix + 1, iy, seed);
        double c = Hash2D(ix, iy + 1, seed), d = Hash2D(ix + 1, iy + 1, seed);
        double top = a + (b - a) * ux, bot = c + (d - c) * ux;
        return top + (bot - top) * uy;
    }

    private static double Hash2D(int x, int y, int seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177u;
        h ^= h >> 16;
        return (h & 0xFFFF) / 32767.5 - 1.0;
    }
}
