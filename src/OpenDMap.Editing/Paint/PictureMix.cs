using System.Numerics;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Width x Height pixels to fill, each for 1, 2 x 2, 4 x 4 ... pixels of the ground.</summary>
internal readonly ref struct Target(int left, int top, int width, int height, int halves, Span<byte> pixels)
{
    public int Left => left;
    public int Top => top;
    public int Width => width;
    public int Height => height;
    public int Halves => halves;
    public int Step => 1 << halves;
    public PixelRect Place => new(left, top, left + (width << halves), top + (height << halves));
    public Span<byte> Pixels { get; } = pixels;
    public Span<byte> Line(int x, int y, int count) => Pixels.Slice((y * width + x) * 4, count * 4);
    public int FirstX(int x) => Math.Clamp((x - left + Step - 1) >> halves, 0, width);
    public int FirstY(int y) => Math.Clamp((y - top + Step - 1) >> halves, 0, height);

    public PixelRect On(PixelRect place) =>
        new(Math.Clamp(place.Left - left >> halves, 0, width), Math.Clamp(place.Top - top >> halves, 0, height),
            FirstX(place.Right), FirstY(place.Bottom));
}

internal static class PictureMix
{
    private const int Size = PaintPlane.Size, Apart = Size / 4;

    /// <summary>As 0xAARRGGBB.</summary>
    public static uint MeanOf(Picture picture)
    {
        Span<long> sums = stackalloc long[4];
        for (int i = 0; i < picture.Pixels.Length; i++)
            sums[i & 3] += picture.Pixels[i];
        uint mean = 0;
        for (int i = 0; i < 4; i++)
            mean |= (uint)Math.Round(sums[i] / (picture.Pixels.Length / 4.0)) << 8 * i;
        return mean;
    }

    /// <summary>Parts without a picture are left out, as if they weren't there.</summary>
    public static void Blend(PaintedPart[] parts, Func<int, Decoded> pictureOf, int column, int row, Target to)
    {
        var there = new List<(Decoded Picture, uint Corners)>(parts.Length);
        foreach (var part in parts)
            if (pictureOf(part.Texture) is { Picture: not null } picture)
                there.Add((picture, part.Corners));
        if (there.Count == 0)
            return;
        there[0] = (there[0].Picture, CornerPaint.FirstBits([.. there.Select(p => new PaintedPart(0, p.Corners))]));

        int halves = to.Halves, apart = Apart >> halves;
        Span<Vector4> line = stackalloc Vector4[apart];
        for (int square = 0; square < 16; square++)
        {
            int x0 = column * Size + square % 4 * Apart, y0 = row * Size + square / 4 * Apart;
            int left = to.FirstX(x0), right = to.FirstX(x0 + Apart), top = to.FirstY(y0), bottom = to.FirstY(y0 + Apart);
            if (left >= right || top >= bottom)
                continue;
            // nothing is seen of what lies below a part that covers the square
            int lowest = 0;
            for (int i = there.Count - 1; i > 0 && lowest == 0; i--)
                if (there[i].Picture.Opaque && CornerPaint.Square(there[i].Corners, square % 4, square / 4) == 15)
                    lowest = i;
            int from = to.Left + (left << halves) - x0 >> halves;
            for (int y = top; y < bottom; y++)
            {
                int down = to.Top + (y << halves);
                line.Clear();
                for (int i = lowest; i < there.Count; i++)
                    if (CornerPaint.Square(there[i].Corners, square % 4, square / 4) is > 0 and var kind)
                        AddLine(there[i].Picture, x0 + (from << halves), down, halves,
                            CornerPaint.SmallShares[halves][kind].AsSpan((down - y0 >> halves) * apart + from, right - left), line);
                Write(line[..(right - left)], to.Line(left, y, right - left));
            }
        }
    }

    /// <param name="x">Where on the ground the line begins.</param>
    /// <param name="shares">How much of the texture is seen, for each pixel.</param>
    private static void AddLine(Decoded texture, int x, int y, int halves, ReadOnlySpan<float> shares, Span<Vector4> line)
    {
        var picture = texture.Picture!;
        int row = Math.Min(y % texture.Height >> halves, picture.Height - 1);
        var pixels = picture.Pixels.AsSpan(row * picture.Width * 4, picture.Width * 4);
        int at = Math.Min(x % texture.Width >> halves, picture.Width - 1) * 4;
        for (int i = 0; i < shares.Length; i++, at = at + 4 == pixels.Length ? 0 : at + 4)
        {
            float share = texture.Opaque ? shares[i] : shares[i] * pixels[at + 3] / 255;
            if (share >= 1)
                line[i] = new(pixels[at], pixels[at + 1], pixels[at + 2], 255);
            else
                line[i] += (new Vector4(pixels[at], pixels[at + 1], pixels[at + 2], 255) - line[i]) * share;
        }
    }

    /// <summary>From colours times alpha, 0 to 255 all of them.</summary>
    private static void Write(ReadOnlySpan<Vector4> line, Span<byte> to)
    {
        for (int x = 0; x < line.Length; x++)
        {
            var colour = line[x];
            float alpha = colour.W;
            if (alpha < 0.5f)
                to.Slice(x * 4, 4).Clear();
            else
            {
                colour = colour * (255 / alpha) + new Vector4(0.5f);
                to[x * 4] = (byte)colour.X;
                to[x * 4 + 1] = (byte)colour.Y;
                to[x * 4 + 2] = (byte)colour.Z;
                to[x * 4 + 3] = (byte)(alpha + 0.5f);
            }
        }
    }

    /// <summary>
    /// <paramref name="picture"/> is only the <paramref name="part"/> of one of <paramref name="full"/> size. Between its pixels the
    /// colours are mixed, as in the game; in small each pixel is the mean of a few places.
    /// </summary>
    public static void Scale(Picture picture, PixelRect part, PixelRect place, (int Width, int Height) full, Target to)
    {
        var on = to.On(place);
        if (on.Left >= on.Right)
            return;
        int wide = place.Width, high = place.Height, x0 = to.Left - place.Left, y0 = to.Top - place.Top;
        if ((wide, high) == (full.Width << to.Halves, full.Height << to.Halves) && ((x0 | y0) & to.Step - 1) == 0)
        {
            int across = (x0 >> to.Halves) + on.Left - part.Left, down = (y0 >> to.Halves) - part.Top;
            for (int y = on.Top; y < on.Bottom; y++)
                picture.Pixels.AsSpan(((down + y) * picture.Width + across) * 4, on.Width * 4).CopyTo(to.Line(on.Left, y, on.Width));
            return;
        }
        // places beside each other are at most one pixel of the picture apart
        int places = to.Halves == 0 ? 1 : (int)Math.Ceiling(Math.Max((double)full.Width / wide, (double)full.Height / high) * to.Step);
        double apart = (double)to.Step / places;
        var line = new Vector4[on.Width];
        for (int y = on.Top; y < on.Bottom; y++)
        {
            Array.Clear(line);
            for (int i = 0; i < places * places; i++)
            {
                var (upper, lower, down) =
                    Between(y0 + (y << to.Halves) + (i / places + 0.5) * apart, full.Height, high, part.Top, picture.Height);
                for (int x = on.Left; x < on.Right; x++)
                {
                    var (before, after, across) =
                        Between(x0 + (x << to.Halves) + (i % places + 0.5) * apart, full.Width, wide, part.Left, picture.Width);
                    line[x - on.Left] += Vector4.Lerp(Vector4.Lerp(At(before, upper), At(after, upper), across),
                        Vector4.Lerp(At(before, lower), At(after, lower), across), down);
                }
            }
            if (places > 1)
                for (int x = 0; x < line.Length; x++)
                    line[x] /= places * places;
            Write(line, to.Line(on.Left, y, line.Length));
        }

        static (int Before, int After, float Part) Between(double at, int pixels, int over, int first, int count)
        {
            double exact = Math.Clamp(at * pixels / over - 0.5, 0, pixels - 1);
            int before = (int)exact;
            return (before - first, Math.Min(before + 1 - first, count - 1), (float)(exact - before));
        }

        // colour times alpha, or the colour of clear pixels would show beside them
        Vector4 At(int x, int y)
        {
            var pixel = picture.Pixels.AsSpan((y * picture.Width + x) * 4, 4);
            float alpha = pixel[3] / 255f;
            return new(pixel[0] * alpha, pixel[1] * alpha, pixel[2] * alpha, pixel[3]);
        }
    }
}
