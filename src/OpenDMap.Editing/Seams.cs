using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Whether pictures can lie side by side: the step across the rim must not be much larger than the steps inside, and nowhere may a patch of
/// another colour be cut off. The limits are where no edge is seen yet on real grounds.
/// </summary>
internal sealed class Seams
{
    private const double Fine = 1.6, Coarse = 1.85, Cut = 12;

    private sealed record Rims(float[] Left, float[] Right, float[] Top, float[] Bottom, double InsideAcross, double InsideDown)
    {
        /// <param name="every">Only steps at every so many: a DXT picture has its own at every fourth pixel.</param>
        public static Rims Of(float[] values, int width, int height, int every)
        {
            float[] Column(int x) => [.. Enumerable.Range(0, height * 3).Select(i => values[(i / 3 * width + x) * 3 + i % 3])];
            float[] Row(int y) => values[(y * width * 3)..((y + 1) * width * 3)];
            double across = 0, down = 0;
            for (int y = 0; y < height; y++)
                for (int i = every; i < width; i += every)
                    for (int c = 0, at = (y * width + i) * 3; c < 3; c++, at++)
                        across += Math.Abs(values[at] - values[at - 3]);
            for (int y = every; y < height; y += every)
                for (int at = y * width * 3, end = at + width * 3; at < end; at++)
                    down += Math.Abs(values[at] - values[at - width * 3]);
            return new(Column(0), Column(width - 1), Row(0), Row(height - 1), across / ((width - 1) / every * height * 3),
                down / ((height - 1) / every * width * 3));
        }

        /// <summary>The largest step in the mean colour of four values side by side. Over the whole rim it would hardly count.</summary>
        public double CutTo(Rims right, Rims below)
        {
            return Math.Max(Most(Right, right.Left), Most(Bottom, below.Top));

            static double Most(float[] a, float[] b)
            {
                double most = 0;
                for (int from = 0; from < a.Length; from += 12)
                    for (int c = 0; c < 3; c++)
                    {
                        double sum = 0;
                        int count = 0;
                        for (int i = from + c; i < Math.Min(a.Length, from + 12); i += 3, count++)
                            sum += a[i] - b[i];
                        most = Math.Max(most, Math.Abs(sum) / count);
                    }
                return most;
            }
        }

        /// <summary>The larger step to a picture on the right or below; 1: as large as those inside.</summary>
        public double StepTo(Rims right, Rims below)
        {
            const double little = 0.25; // or a hardly visible step in a calm picture would count as large
            return Math.Max((Step(Right, right.Left) + little) / (InsideAcross + little),
                (Step(Bottom, below.Top) + little) / (InsideDown + little));

            static double Step(float[] a, float[] b)
            {
                double sum = 0;
                for (int i = 0; i < a.Length; i++)
                    sum += Math.Abs(a[i] - b[i]);
                return sum / a.Length;
            }
        }
    }

    private readonly Rims fine, coarse;
    public int Width { get; }
    public int Height { get; }

    public Seams(Picture picture)
    {
        Width = picture.Width;
        Height = picture.Height;
        float[] pixels = new float[Width * Height * 3];
        for (int i = 0; i < Width * Height; i++)
            for (int c = 0; c < 3; c++)
                pixels[i * 3 + c] = picture.Pixels[i * 4 + c];
        fine = Rims.Of(pixels, Width, Height, 4);
        int columns = Width / 8, rows = Height / 8;
        float[] means = new float[columns * rows * 3];
        for (int y = 0; y < rows * 8; y++)
            for (int x = 0; x < columns * 8; x++)
                for (int c = 0; c < 3; c++)
                    means[(y / 8 * columns + x / 8) * 3 + c] += pixels[(y * Width + x) * 3 + c] / 64;
        coarse = Rims.Of(means, columns, rows, 1);
    }

    /// <summary>The other can lie on its right and below it; if that is itself, it repeats without a visible edge.</summary>
    public bool Fits(Seams other) => (Width, Height) == (other.Width, other.Height) && fine.StepTo(other.fine, other.fine) < Fine
        && coarse.StepTo(other.coarse, other.coarse) < Coarse
        && coarse.CutTo(other.coarse, other.coarse) <= Cut;

    /// <summary>
    /// Null unless the picture is good to repeat over a large place: it fits itself, and no part stands out as a stone or a bush would.
    /// </summary>
    public static Seams? OfEven(Picture picture)
    {
        int width = picture.Width, height = picture.Height, count = width * height, clear = 0;
        if (width < 16 || height < 16)
            return null;
        double sum = 0, squares = 0;
        int columns = width / 16, rows = height / 16;
        double[] parts = new double[columns * rows];
        for (int y = 0, i = 0; y < height; y++)
            for (int x = 0; x < width; x++, i += 4)
            {
                double grey = (picture.Pixels[i] + picture.Pixels[i + 1] + picture.Pixels[i + 2]) / 3.0;
                (sum, squares) = (sum + grey, squares + grey * grey);
                if (picture.Pixels[i + 3] <= 250)
                    clear++;
                if (x / 16 < columns && y / 16 < rows)
                    parts[y / 16 * columns + x / 16] += grey / 256;
            }
        double mean = sum / count;
        if (clear * 1000L >= count || squares / count - mean * mean <= 1 || parts.Any(p => Math.Abs(p - mean) >= 14))
            return null;
        var seams = new Seams(picture);
        return seams.Fits(seams) ? seams : null;
    }
}
