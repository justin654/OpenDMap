namespace OpenDMap.Editing;

/// <summary>
/// Renders 2.5D vertical rock/stone cliff wall faces (<see cref="PaintSource.IsCliff"/>) across <see cref="CliffStyle"/> profiles
/// (Rocky, Spire stalactites, Mesa sedimentary strata, and Podium carved masonry) with directional SW/SE/overhang lighting.
/// </summary>
internal static class CliffPixels
{
    public static void Draw(PixelCache pictures, PaintSource source, Target to)
    {
        if (source.Paths.IsEmpty)
        {
            RepeatedTextures.FillMagenta(to.Pixels);
            return;
        }

        var (style, face) = PaintSource.DecodeCliffHeight(source.Height);

        // Sample the first texture sheet at half vertical frequency (2x vertical stretch) so 2:1 isometric ground
        // textures un-foreshorten into natural vertical cliff faces without 256px variant seams.
        int halfTop = to.Top >> 1;
        int srcH = (to.Height >> 1) + 3;
        using var rented = new RentedBytes(to.Width * srcH * 4);
        var srcTarget = new Target(to.Left, halfTop, to.Width, srcH, to.Halves, rented.Span);
        string[] singleRockSheet = [source.Paths[0]];
        RepeatedTextures.Draw(pictures, singleRockSheet, srcTarget);

        int stride = to.Width * 4;
        int topOdd = to.Top & 1;

        for (int y = 0; y < to.Height; y++)
        {
            int wy = y + topOdd;
            int sy0 = Math.Clamp(wy >> 1, 0, srcH - 1);
            int sy1 = Math.Clamp(sy0 + 1, 0, srcH - 1);
            bool blendRow = (wy & 1) != 0;

            var row0 = rented.Span.Slice(sy0 * stride, stride);
            var row1 = rented.Span.Slice(sy1 * stride, stride);
            var dstRow = to.Pixels.Slice(y * stride, stride);

            int gy = to.Top + (y << to.Halves);

            for (int x = 0; x < to.Width; x++)
            {
                int i = x * 4;
                int b = blendRow ? (row0[i] + row1[i] + 1) >> 1 : row0[i];
                int g = blendRow ? (row0[i + 1] + row1[i + 1] + 1) >> 1 : row0[i + 1];
                int r = blendRow ? (row0[i + 2] + row1[i + 2] + 1) >> 1 : row0[i + 2];

                int gx = to.Left + (x << to.Halves);
                double relief = ComputeStyleRelief(style, gx, gy);

                double mulR, mulG, mulB;
                if (face == CliffFace.Lit)
                {
                    double v = Math.Clamp(0.87 + relief * 0.26, 0.44, 1.18);
                    mulR = v * 1.03;
                    mulG = v * 0.98;
                    mulB = v * 0.91;
                }
                else if (face == CliffFace.Shadow)
                {
                    double v = Math.Clamp(0.49 + relief * 0.17, 0.24, 0.72);
                    mulR = v * 0.90;
                    mulG = v * 0.96;
                    mulB = v * 1.12;
                }
                else
                {
                    double v = Math.Clamp(0.27 + relief * 0.09, 0.13, 0.42);
                    mulR = v * 0.88;
                    mulG = v * 0.93;
                    mulB = v * 1.05;
                }

                dstRow[i] = (byte)Math.Clamp((int)(b * mulB + 0.5), 0, 255);
                dstRow[i + 1] = (byte)Math.Clamp((int)(g * mulG + 0.5), 0, 255);
                dstRow[i + 2] = (byte)Math.Clamp((int)(r * mulR + 0.5), 0, 255);
                dstRow[i + 3] = 255;
            }
        }
    }

    private static double ComputeStyleRelief(CliffStyle style, int gx, int gy)
    {
        switch (style)
        {
            case CliffStyle.Spire:
            {
                // Sharp vertical stalactitefacets & deep vertical spire ridges
                double ridge = 1.0 - 2.0 * Math.Abs(PaintStroke.EdgeNoise(gx * 1.85, gy * 0.14, 311));
                double fine = PaintStroke.EdgeNoise(gx * 6.4, gy * 0.45, 433);
                return ridge * 0.78 + fine * 0.25;
            }
            case CliffStyle.Mesa:
            {
                // Pronounced horizontal sedimentary rock bands & stepped canyon shelves
                double warp = PaintStroke.EdgeNoise(gx * 0.55, gy * 0.35, 613) * 5.5;
                double bandWave = Math.Sin((gy + warp) * 0.42);
                double terrace = bandWave > 0.55 ? 0.65 : bandWave < -0.55 ? -0.65 : bandWave * 0.5;
                double vertCrack = PaintStroke.EdgeNoise(gx * 2.1, gy * 0.30, 311);
                return terrace * 0.72 + vertCrack * 0.32;
            }
            case CliffStyle.Podium:
            {
                // Chiseled architectural ashlar masonry courses (clean horizontal stone rows + staggered vertical mortar joints)
                int course = Math.Abs(gy) / 12;
                int rowMod = Math.Abs(gy) % 12;
                int stagX = Math.Abs(gx + (course & 1) * 18) % 36;
                bool isMortar = rowMod == 0 || stagX == 0;
                bool isBevelHighlight = rowMod == 1 || stagX == 1;
                double subtleGrain = PaintStroke.EdgeNoise(gx * 3.0, gy * 3.0, 701) * 0.08;
                return (isMortar ? -0.68 : isBevelHighlight ? 0.34 : 0.04) + subtleGrain;
            }
            default: // CliffStyle.Rocky
            {
                double columnCrack = PaintStroke.EdgeNoise(gx * 2.35, gy * 0.25, 311);
                double fineFissure = PaintStroke.EdgeNoise(gx * 5.8, gy * 0.75, 433);
                double strata = PaintStroke.EdgeNoise(gx * 0.35, gy * 1.85, 577);
                return columnCrack * 0.68 + fineFissure * 0.22 + strata * 0.18;
            }
        }
    }
}
