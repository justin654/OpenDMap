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
}
