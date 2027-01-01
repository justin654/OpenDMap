using System.Collections.Concurrent;

namespace OpenDMap.Editing;

/// <summary>
/// One stroke of the brush. A <paramref name="source"/> of -1 is the original. <paramref name="soft"/> and <paramref name="strength"/> in
/// percent. With <paramref name="corners"/> it sets corners of a blended ground, with <paramref name="squares"/> it paints whole squares
/// without a soft edge.
/// </summary>
/// <remarks>Going over a place twice doesn't add up: a mask for each tile keeps the strongest cover so far, and every answer is made from
/// the paint before the stroke.</remarks>
public sealed class PaintStroke
{
    private const int Size = PaintPlane.Size;
    /// <summary>Up and down count double: the brush is twice as wide as high, as the ground is seen from the side.</summary>
    private const int Flat = MapGeometry.CellWidth / MapGeometry.CellHeight;

    private readonly record struct Ring(double Radius, double Core, double Jitter, int Seed, bool AllowSquares);

    private sealed class Mask(bool withOuter, bool withSkyBrink)
    {
        public readonly byte[] Cover = new byte[PaintPlane.Count];
        public readonly byte[]? OuterCover = withOuter ? new byte[PaintPlane.Count] : null;
        public readonly byte[]? SoftOuterCover = withSkyBrink ? new byte[PaintPlane.Count] : null;
        public readonly byte[]? SkyInnerCover = withSkyBrink && withOuter ? new byte[PaintPlane.Count] : null;
        public bool Full;
    }

    private readonly GroundPaint before;
    private readonly GroundPixels pixels;
    private readonly int source;
    private readonly double widthPixels;
    private readonly bool squares;
    private readonly int rimSource;
    private readonly bool onCorners;
    private readonly bool hasRim;
    private readonly bool splitSkyLand;
    private readonly double reachRadius;
    private readonly int most;
    private readonly Ring innerRing;
    private readonly Ring outerRing;
    private readonly Ring softNoRimRing;
    private readonly Ring softOuterRing;
    private readonly Ring skyInnerRing;
    private readonly Ring skyBrinkRing;
    private readonly ConcurrentDictionary<(int, int), Mask> masks = new();
    private readonly HashSet<int> set = [];
    private readonly (GroundPaint Paint, int Own) original;
    private GroundPaint? now;
    private (double X, double Y)? last;

    public PaintStroke(GroundPaint before, GroundPixels pixels, int source, double widthPixels, int soft, int strength,
        bool corners, bool squares = false, int rimSource = -1, double rimPixels = 0, bool hardOuter = false,
        bool organic = false, bool hardOnlyOverSky = false)
    {
        this.before = before;
        this.pixels = pixels;
        this.source = source;
        this.widthPixels = widthPixels;
        this.squares = squares;
        this.rimSource = rimSource;

        onCorners = corners && CornerPaint.Takes(before, source);
        bool isHole = source >= 0 && before.Sources[source].Kind == PaintKind.Empty;
        hasRim = !onCorners && rimSource >= 0 && rimSource != source && rimPixels > 0;
        splitSkyLand = hardOuter && hardOnlyOverSky && !squares && !onCorners && !isHole;

        (innerRing, outerRing, softNoRimRing, softOuterRing, skyInnerRing, skyBrinkRing, reachRadius) =
            BuildRings(widthPixels, soft, squares, rimPixels, hardOuter, organic, onCorners, isHole, hasRim);
        most = TileEdits.MostOf(strength);
        original = source < 0 ? PaintEdits.WithOriginal(before) : (before, -1);
    }

    private static (Ring Inner, Ring Outer, Ring SoftNoRim, Ring SoftOuter, Ring SkyInner, Ring SkyBrink, double Reach)
        BuildRings(double width, int soft, bool squares, double rimPx, bool hardOuter, bool organic, bool onCorners, bool isHole, bool hasRim)
    {
        double r = width / 2, softClamp = Math.Clamp(soft, 0, 100), softPct = softClamp / 100.0, rim = Math.Max(0, rimPx);
        double outR = isHole && hardOuter ? r + Math.Min(rim, 8.0) : r + rim;
        double jitBase = organic && !squares ? (rimPx > 0 ? rimPx : width * 0.22) : 0;
        double inJit = jitBase > 0 ? Math.Clamp(jitBase * 0.30, 3.0, 18.0) : 0;
        double outJit = jitBase > 0 ? Math.Clamp(jitBase * 0.36, 4.0, 22.0) : 0;
        double core = InnerCore(r, softPct, rimPx, hardOuter, onCorners, hasRim, isHole);
        double outCore = OuterCore(outR, r, softPct, rim, hardOuter, isHole);
        return (new(r, core, isHole ? outJit : inJit, isHole ? 53 : 17, squares),
            new(outR, outCore, outJit, 53, squares),
            new(r, r * (1 - Math.Max(45, softClamp) / 100.0), inJit, 17, false),
            new(outR, Math.Max(0, outR - Math.Max(6.0, rim * 0.72)), outJit, 53, squares),
            new(r, Math.Max(0, r - 9.0), outJit, 53, false),
            new(r + 6.0, Math.Max(0, r + 4.2), outJit, 53, false),
            (hasRim ? outR : r) + Math.Max(inJit, outJit));
    }

    private static double InnerCore(double r, double softPct, double rimPx, bool hardOuter, bool onCorners, bool hasRim, bool isHole) =>
        !onCorners && hardOuter && (!hasRim || isHole) ? Math.Max(0, r - 1.8)
        : hasRim ? Math.Max(0, r - Math.Min(r * softPct, rimPx * 0.85))
        : r * (1 - softPct);

    private static double OuterCore(double outR, double r, double softPct, double rim, bool hardOuter, bool isHole) =>
        isHole && hardOuter ? Math.Max(0, outR - 5.0)
        : hardOuter ? Math.Max(0, outR - 1.8)
        : Math.Max(0, outR - Math.Max(2.0, Math.Max(rim * 0.65, r * softPct)));

    public GroundPaint? CurrentPaint => now;
    public PixelRect? TouchedBox { get; private set; }

    /// <summary>From 0 at 0 to 1 at 1, slowly at both ends.</summary>
    internal static double Smooth(double t) => t >= 1 ? 1 : t <= 0 ? 0 : t * t * (3 - 2 * t);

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
        if (onCorners)
        {
            var pts = CornerPaint.Under(pixels.Base, from, to.X, to.Y, widthPixels).Select(c => c.X + c.Y * before.CornerColumns);
            return now = CornerPaint.Paint(before, now ?? before, pts, set, source);
        }
        var box = BoxOf(from, to);
        TouchedBox = TouchedBox is { } prev
            ? new(Math.Min(prev.Left, box.Left), Math.Min(prev.Top, box.Top), Math.Max(prev.Right, box.Right), Math.Max(prev.Bottom, box.Bottom))
            : box;
        double reach = Math.Sqrt(Size * Size / 4.0 * (1 + Flat * Flat)) + reachRadius;
        var next = PaintTiles.Change(now ?? original.Paint, box, (column, row, tile) =>
        {
            if (Away((column + 0.5) * Size, (row + 0.5) * Size, from, to) > reach)
                return tile;
            var mask = masks.GetOrAdd((column, row), _ => new(hasRim, splitSkyLand));
            return Grow(mask, PaintTiles.Part(before.Under, box, column, row), column * Size, row * Size, from, to)
                ? Painted(mask, column, row)
                : tile;
        }, default);
        return ReferenceEquals(next, original.Paint) ? before : now = next;
    }

    private PixelRect BoxOf((double X, double Y) from, (double X, double Y) to)
    {
        double over = squares ? GroundColours.Square : 0;
        double left = Math.Min(from.X, to.X) - reachRadius - over, right = Math.Max(from.X, to.X) + reachRadius + over;
        double top = Math.Min(from.Y, to.Y) - reachRadius / Flat - over, bottom = Math.Max(from.Y, to.Y) + reachRadius / Flat + over;
        return new((int)Math.Floor(Math.Max(-1, left)), (int)Math.Floor(Math.Max(-1, top)),
            (int)Math.Ceiling(Math.Clamp(right, 0, before.Columns * Size)), (int)Math.Ceiling(Math.Clamp(bottom, 0, before.Rows * Size)));
    }

    private PaintTile? Painted(Mask mask, int column, int row)
    {
        var tile = before.Tile(column, row);
        using var skyBuf = new RentedBytes(splitSkyLand ? PaintPlane.Count : 0);
        if (splitSkyLand)
            ComputeSkyShare(tile, column, row, skyBuf.Span);

        int id = source < 0 && original.Own >= 0 && CornerPaint.Any(before, column, row) ? original.Own : source;
        if (hasRim)
        {
            using var innerBuf = new RentedBytes(PaintPlane.Count);
            using var outerBuf = new RentedBytes(PaintPlane.Count);
            ResolveLayer(mask.SkyInnerCover, mask.Cover, mask.Cover, default, skyBuf.Span, innerBuf.Span);
            ResolveLayer(mask.OuterCover, mask.SoftOuterCover, mask.OuterCover!, innerBuf.Span, skyBuf.Span, outerBuf.Span);
            if (source >= 0)
                pixels.Limit(before.Sources[source], column, row, innerBuf.Span);
            pixels.Limit(before.Sources[rimSource], column, row, outerBuf.Span);
            return TileEdits.PutWithRim(tile, id, innerBuf.Span, rimSource, outerBuf.Span);
        }

        if (source < 0)
            return TileEdits.Put(tile, id, mask.Cover);

        using var cover = new RentedBytes(PaintPlane.Count);
        ResolveLayer(mask.Cover, mask.SoftOuterCover, mask.Cover, default, skyBuf.Span, cover.Span);
        pixels.Limit(before.Sources[source], column, row, cover.Span);
        return TileEdits.Put(tile, source, cover.Span);
    }

    private void ResolveLayer(
        byte[]? hard, byte[]? soft, byte[] fallback, ReadOnlySpan<byte> floor, ReadOnlySpan<byte> sky, Span<byte> dest)
    {
        if (!splitSkyLand || hard is null || soft is null)
        {
            fallback.CopyTo(dest);
            return;
        }
        for (int i = 0; i < PaintPlane.Count; i++)
        {
            int mixed = (hard[i] * sky[i] + soft[i] * (255 - sky[i]) + 127) / 255;
            dest[i] = (byte)(!floor.IsEmpty && mixed < floor[i] ? floor[i] : mixed);
        }
    }

    private void ComputeSkyShare(PaintTile? tile, int column, int row, Span<byte> sky)
    {
        bool baseSolid = CliffEdits.IsBasePieceSolid(pixels.Base, column, row);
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

    private static bool Takes(double x, double y, (double X, double Y) from, (double X, double Y) to, double radius) =>
        Away(GroundColours.MiddleOf(x), GroundColours.MiddleOf(y), from, to) <= radius;

    internal static IEnumerable<SquareRow> SquaresUnder(double x, double y, double widthPixels)
    {
        const int side = GroundColours.Square;
        double radius = widthPixels / 2;
        int first = (int)Math.Floor((x - radius) / side) * side, last = (int)Math.Ceiling((x + radius) / side) * side;
        for (int top = (int)Math.Floor((y - radius / Flat) / side) * side; top < y + radius / Flat; top += side)
        {
            int left = first, right = last;
            while (left < right && !Takes(left, top, (x, y), (x, y), radius)) left += side;
            while (right > left && !Takes(right - side, top, (x, y), (x, y), radius)) right -= side;
            if (left < right)
                yield return new(left, top, right);
        }
    }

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

    private bool Grow(Mask mask, PixelRect part, int left, int top, (double X, double Y) from, (double X, double Y) to)
    {
        if (mask.Full)
            return false;

        bool grown = false;
        bool same = innerRing.Jitter == 0 && outerRing.Jitter == 0 && !splitSkyLand
            && Eval(innerRing, left, top, part.Left, part.Top, from, to) == most
            && Eval(innerRing, left, top, part.Right - 1, part.Top, from, to) == most
            && Eval(innerRing, left, top, part.Left, part.Bottom - 1, from, to) == most
            && Eval(innerRing, left, top, part.Right - 1, part.Bottom - 1, from, to) == most;

        for (int y = part.Top; y < part.Bottom; y++)
            for (int x = part.Left; x < part.Right; x++)
                grown |= GrowPixel(mask, left, top, x, y, same, from, to);

        mask.Full = !splitSkyLand && !mask.Cover.AsSpan().ContainsAnyExcept((byte)most);
        return grown;
    }

    private bool GrowPixel(Mask mask, int left, int top, int x, int y, bool same, (double X, double Y) from, (double X, double Y) to)
    {
        int i = y * Size + x;
        bool grown = Raise(mask.Cover, i, same ? most : Eval(innerRing, left, top, x, y, from, to));
        if (!hasRim)
            return splitSkyLand ? grown | Raise(mask.SoftOuterCover!, i, Eval(softNoRimRing, left, top, x, y, from, to)) : grown;

        if (!splitSkyLand)
            return grown | Raise(mask.OuterCover!, i, same ? most : Math.Max(Eval(outerRing, left, top, x, y, from, to), mask.Cover[i]));

        grown |= Raise(mask.SkyInnerCover!, i, Eval(skyInnerRing, left, top, x, y, from, to));
        grown |= Raise(mask.OuterCover!, i, Math.Max(Eval(skyBrinkRing, left, top, x, y, from, to), mask.SkyInnerCover![i]));
        return grown | Raise(mask.SoftOuterCover!, i, Math.Max(Eval(softOuterRing, left, top, x, y, from, to), mask.Cover[i]));

        bool Raise(byte[] dst, int idx, int value)
        {
            if (dst[idx] >= most || value <= dst[idx])
                return false;
            dst[idx] = (byte)value;
            return true;
        }
    }

    private int Eval(Ring ring, int left, int top, int x, int y, (double X, double Y) from, (double X, double Y) to)
    {
        if (ring.AllowSquares)
            return Takes(left + x, top + y, from, to, ring.Radius) ? most : 0;
        double gx = left + x + 0.5, gy = top + y + 0.5;
        double d = Away(gx, gy, from, to) + (ring.Jitter > 0 ? EdgeNoise(gx, gy, ring.Seed) * ring.Jitter : 0);
        return (int)(Smooth((ring.Radius - d) / Math.Max(1, ring.Radius - ring.Core)) * most + 0.5);
    }

    /// <summary>Deterministic 3-octave world-space FBM value noise in [-1..+1] (isometric 2:1 aspect compensated).</summary>
    internal static double EdgeNoise(double gx, double gy, int seed)
    {
        double sy = gy * Flat;
        return ValueNoise(gx / 76.0, sy / 76.0, seed) * 0.56
             + ValueNoise(gx / 26.0, sy / 26.0, seed + 101) * 0.30
             + ValueNoise(gx / 9.0, sy / 9.0, seed + 211) * 0.14;
    }

    private static double ValueNoise(double x, double y, int seed)
    {
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        double fx = x - ix, fy = y - iy;
        double ux = fx * fx * (3 - 2 * fx), uy = fy * fy * (3 - 2 * fy);
        double top = Hash2D(ix, iy, seed) + (Hash2D(ix + 1, iy, seed) - Hash2D(ix, iy, seed)) * ux;
        double bot = Hash2D(ix, iy + 1, seed) + (Hash2D(ix + 1, iy + 1, seed) - Hash2D(ix, iy + 1, seed)) * ux;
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
