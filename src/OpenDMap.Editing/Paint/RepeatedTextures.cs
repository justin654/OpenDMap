using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Textures that repeat on the ground's own grid.</summary>
internal static class RepeatedTextures
{
    /// <summary>Several paths are a family: one is taken for each repeat. Their clear pixels stay clear.</summary>
    public static void Draw(PixelCache pictures, IReadOnlyList<string> paths, Target to, bool stochastic = false)
    {
        int halves = to.Halves;
        Decoded Lookup(string path) => stochastic ? pictures.FindStochastic(path, halves) : pictures.Find(path, halves);
        if (Lookup(paths[0]) is not { Picture: { } first, Width: var width, Height: var height })
        {
            FillMagenta(to.Pixels);
            return;
        }
        var all = to.Place;
        for (int row = all.Top / height; row * height < all.Bottom; row++)
            for (int column = all.Left / width; column * width < all.Right; column++)
            {
                var picture = first;
                if (!stochastic && paths.Count > 1)
                    picture = Lookup(paths[(int)(GroundPixels.Hash(column, row) % paths.Count)]).Picture;
                int left = to.FirstX(column * width), right = to.FirstX((column + 1) * width);
                int from = Math.Max(0, all.Left + (left << to.Halves) - column * width >> to.Halves);
                for (int y = to.FirstY(row * height); y < to.FirstY((row + 1) * height); y++)
                {
                    var line = to.Line(left, y, right - left);
                    int down = all.Top + (y << to.Halves) - row * height >> to.Halves;
                    // the members of a family have one size, or something is wrong with this one
                    if (picture is null || picture.Width != first.Width || picture.Height != first.Height)
                        FillMagenta(line);
                    else
                        Copy(picture.Pixels.AsSpan(Math.Min(down, first.Height - 1) * first.Width * 4, first.Width * 4), from, line);
                }
            }
    }

    /// <summary>If the size of a picture can't be halved so often, its last pixel comes twice.</summary>
    private static void Copy(ReadOnlySpan<byte> pixels, int from, Span<byte> line)
    {
        int count = Math.Min(line.Length, pixels.Length - from * 4);
        if (count > 0)
            pixels.Slice(from * 4, count).CopyTo(line);
        for (int at = Math.Max(0, count); at < line.Length; at += 4)
            pixels[^4..].CopyTo(line[at..]);
    }

    public static void FillMagenta(Span<byte> to)
    {
        for (int i = 0; i < to.Length; i += 4)
            Decoded.Magenta.Picture!.Pixels.CopyTo(to[i..]);
    }
}
