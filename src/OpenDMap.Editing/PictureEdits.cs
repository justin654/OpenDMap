using System.Numerics;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public static class PictureEdits
{
    /// <summary>What has at most this alpha is clear once it is a .dds.</summary>
    private const int Clear = 8;

    /// <summary>Smaller: each pixel is the mean of what it covers. Larger: soft between the pixels.</summary>
    public static Picture Scale(Picture picture, int width, int height)
    {
        if ((width, height) == (picture.Width, picture.Height))
            return picture;
        var (columns, rows) = (Shares(picture.Width, width), Shares(picture.Height, height));
        byte[] from = picture.Pixels, to = new byte[width * height * 4];
        Parallel.For(0, height, () => new Vector4[picture.Width], (y, _, line) =>
        {
            Array.Clear(line);
            for (int i = 0, at = rows[y].First * picture.Width * 4; i < rows[y].Parts.Length; i++)
                for (int x = 0; x < line.Length; x++, at += 4)
                    // clear pixels have no say in the colour
                    line[x] += new Vector4(from[at], from[at + 1], from[at + 2], 255) * (from[at + 3] * rows[y].Parts[i]);
            for (int x = 0, at = y * width * 4; x < width; x++, at += 4)
            {
                var sum = Vector4.Zero;
                var (first, parts) = columns[x];
                for (int i = 0; i < parts.Length; i++)
                    sum += line[first + i] * parts[i];
                var colour = sum.W > 0 ? sum * (255 / sum.W) : Vector4.Zero;
                to[at] = Whole(colour.X);
                to[at + 1] = Whole(colour.Y);
                to[at + 2] = Whole(colour.Z);
                to[at + 3] = Whole(sum.W / 255);
            }
            return line;
        }, _ => { });
        return new(width, height, to);

        static byte Whole(float value) => (byte)Math.Clamp(value + 0.5f, 0, 255);
    }

    /// <summary>For each new pixel of a side the old ones it is made of, and how much of each.</summary>
    private static (int First, float[] Parts)[] Shares(int from, int to)
    {
        double step = (double)from / to, reach = Math.Max(1, step);
        return [.. Enumerable.Range(0, to).Select(i =>
        {
            double middle = (i + 0.5) * step - 0.5;
            int first = Math.Max(0, (int)Math.Ceiling(middle - reach)), last = Math.Min(from - 1, (int)Math.Floor(middle + reach));
            double[] parts = [.. Enumerable.Range(first, last - first + 1).Select(n => 1 - Math.Abs(n - middle) / reach)];
            double sum = parts.Sum();
            return (first, parts.Select(p => (float)(p / sum)).ToArray());
        })];
    }

    /// <summary>Pixels at most 3 x <paramref name="tolerance"/> off, blue, green and red together, become clear.</summary>
    public static Picture ClearColour(Picture picture, (byte B, byte G, byte R) colour, int tolerance)
    {
        byte[] pixels = [.. picture.Pixels];
        for (int i = 0; i < pixels.Length; i += 4)
            if (Math.Abs(pixels[i] - colour.B) + Math.Abs(pixels[i + 1] - colour.G) + Math.Abs(pixels[i + 2] - colour.R) <= 3 * tolerance)
                pixels[i + 3] = 0;
        return new(picture.Width, picture.Height, pixels);
    }

    /// <summary>The part where at least one of these pictures of one size shows something.</summary>
    public static PixelRect? Seen(IEnumerable<Picture> pictures)
    {
        PixelRect? all = null;
        foreach (var picture in pictures.Distinct())
        {
            int left = picture.Width, top = picture.Height, right = 0, bottom = 0;
            for (int y = 0; y < picture.Height; y++)
            {
                var row = picture.Pixels.AsSpan(y * picture.Width * 4, picture.Width * 4);
                int first = 0, last = picture.Width - 1;
                while (first <= last && row[first * 4 + 3] <= Clear)
                    first++;
                if (first > last)
                    continue;
                while (row[last * 4 + 3] <= Clear)
                    last--;
                (left, top, right, bottom) = (Math.Min(left, first), Math.Min(top, y), Math.Max(right, last + 1), y + 1);
            }
            if (right > 0)
                all = all is not { } a ? new(left, top, right, bottom)
                    : new(Math.Min(a.Left, left), Math.Min(a.Top, top), Math.Max(a.Right, right), Math.Max(a.Bottom, bottom));
        }
        return all;
    }

    /// <summary>The part may reach beyond the picture; it is clear there.</summary>
    public static Picture Cut(Picture picture, PixelRect part)
    {
        if (part == new PixelRect(0, 0, picture.Width, picture.Height))
            return picture;
        int width = part.Right - part.Left, height = part.Bottom - part.Top;
        int left = Math.Max(0, part.Left), wide = Math.Min(picture.Width, part.Right) - left;
        byte[] pixels = new byte[width * height * 4];
        for (int y = Math.Max(0, part.Top); wide > 0 && y < Math.Min(picture.Height, part.Bottom); y++)
        {
            var row = picture.Pixels.AsSpan((y * picture.Width + left) * 4, wide * 4);
            row.CopyTo(pixels.AsSpan(((y - part.Top) * width + left - part.Left) * 4));
        }
        return new(width, height, pixels);
    }

    /// <summary>
    /// The game mixes neighbours, so black clear pixels would make a dark rim: they get the colour of the nearest that isn't clear.
    /// </summary>
    internal static void ColourClear(Picture picture)
    {
        var (width, height, pixels) = picture;
        int[] nearest = new int[width * height];
        for (int i = 0; i < nearest.Length; i++)
            nearest[i] = pixels[i * 4 + 3] > Clear ? i : -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
                Ask(x, y, -1, -1);
            for (int x = width - 1; x >= 0; x--)
                Look(x, y, x + 1, y);
        }
        for (int y = height - 1; y >= 0; y--)
        {
            for (int x = width - 1; x >= 0; x--)
                Ask(x, y, 1, 1);
            for (int x = 0; x < width; x++)
                Look(x, y, x - 1, y);
        }
        for (int i = 0; i < nearest.Length; i++)
            if (nearest[i] >= 0 && nearest[i] != i)
                pixels.AsSpan(nearest[i] * 4, 3).CopyTo(pixels.AsSpan(i * 4));

        void Ask(int x, int y, int across, int down)
        {
            Look(x, y, x + across, y);
            for (int i = -1; i <= 1; i++)
                Look(x, y, x + i, y + down);
        }

        void Look(int x, int y, int fromX, int fromY)
        {
            if ((uint)fromX >= (uint)width || (uint)fromY >= (uint)height || nearest[fromY * width + fromX] is not (>= 0 and var other))
                return;
            ref int mine = ref nearest[y * width + x];
            if (mine < 0 || Away(other, x, y) < Away(mine, x, y))
                mine = other;
        }

        int Away(int pixel, int x, int y) => (pixel % width - x) * (pixel % width - x) + (pixel / width - y) * (pixel / width - y);
    }

    /// <summary>Mirrors pixels left-to-right.</summary>
    public static Picture FlipHorizontal(Picture picture)
    {
        var (width, height, from) = picture;
        byte[] to = new byte[from.Length];
        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
                from.AsSpan(row + (width - 1 - x) * 4, 4).CopyTo(to.AsSpan(row + x * 4, 4));
        }
        return new(width, height, to);
    }

    /// <summary>Mirrors pixels top-to-bottom.</summary>
    public static Picture FlipVertical(Picture picture)
    {
        var (width, height, from) = picture;
        byte[] to = new byte[from.Length];
        int stride = width * 4;
        for (int y = 0; y < height; y++)
            from.AsSpan((height - 1 - y) * stride, stride).CopyTo(to.AsSpan(y * stride, stride));
        return new(width, height, to);
    }

    /// <summary>
    /// Rotates clockwise by <paramref name="degrees"/> with premultiplied-alpha bilinear filtering and an expanded canvas so corners
    /// are never clipped, mapping <paramref name="pivot"/> to <paramref name="newPivot"/> in the output picture.
    /// </summary>
    public static Picture Rotate(Picture picture, double degrees, (double X, double Y) pivot, out (double X, double Y) newPivot)
    {
        double norm = degrees % 360.0;
        if (norm <= -180.0) norm += 360.0;
        else if (norm > 180.0) norm -= 360.0;

        if (Math.Abs(norm) < 0.01)
        {
            newPivot = pivot;
            return picture;
        }
        if (Math.Abs(Math.Abs(norm) - 180.0) < 0.01)
        {
            newPivot = (picture.Width - pivot.X, picture.Height - pivot.Y);
            return FlipVertical(FlipHorizontal(picture));
        }

        double rad = norm * (Math.PI / 180.0);
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        int w = picture.Width, h = picture.Height;

        ReadOnlySpan<(double X, double Y)> corners = [(0, 0), (w, 0), (0, h), (w, h)];
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var (cx, cy) in corners)
        {
            double rx = cx * cos - cy * sin;
            double ry = cx * sin + cy * cos;
            minX = Math.Min(minX, rx);
            minY = Math.Min(minY, ry);
            maxX = Math.Max(maxX, rx);
            maxY = Math.Max(maxY, ry);
        }

        int outW = Math.Clamp((int)Math.Ceiling(maxX - minX), 1, 4096);
        int outH = Math.Clamp((int)Math.Ceiling(maxY - minY), 1, 4096);
        newPivot = (pivot.X * cos - pivot.Y * sin - minX, pivot.X * sin + pivot.Y * cos - minY);

        byte[] from = picture.Pixels;
        byte[] to = new byte[outW * outH * 4];

        Parallel.For(0, outH, dy =>
        {
            double ry = dy + 0.5 + minY;
            int rowAt = dy * outW * 4;
            for (int dx = 0; dx < outW; dx++)
            {
                double rx = dx + 0.5 + minX;
                double sx = rx * cos + ry * sin - 0.5;
                double sy = -rx * sin + ry * cos - 0.5;
                if (sx < -0.5 || sy < -0.5 || sx >= w - 0.5 || sy >= h - 0.5)
                    continue;

                int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                float fx = (float)(sx - x0), fy = (float)(sy - y0);
                Vector4 sum = SamplePremul(from, w, h, x0, y0) * ((1 - fx) * (1 - fy))
                    + SamplePremul(from, w, h, x0 + 1, y0) * (fx * (1 - fy))
                    + SamplePremul(from, w, h, x0, y0 + 1) * ((1 - fx) * fy)
                    + SamplePremul(from, w, h, x0 + 1, y0 + 1) * (fx * fy);
                if (sum.W <= 0.5f)
                    continue;

                Vector4 col = sum * (255f / sum.W);
                int at = rowAt + dx * 4;
                to[at] = (byte)Math.Clamp(col.X + 0.5f, 0, 255);
                to[at + 1] = (byte)Math.Clamp(col.Y + 0.5f, 0, 255);
                to[at + 2] = (byte)Math.Clamp(col.Z + 0.5f, 0, 255);
                to[at + 3] = (byte)Math.Clamp(sum.W + 0.5f, 0, 255);
            }
        });

        return new(outW, outH, to);

        static Vector4 SamplePremul(byte[] src, int width, int height, int x, int y)
        {
            if ((uint)x >= (uint)width || (uint)y >= (uint)height)
                return Vector4.Zero;
            int idx = (y * width + x) * 4;
            float a = src[idx + 3];
            return a <= 0 ? Vector4.Zero : new Vector4(src[idx], src[idx + 1], src[idx + 2], 255f) * (a / 255f);
        }
    }
}
