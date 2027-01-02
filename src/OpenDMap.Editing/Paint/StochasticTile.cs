using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Histogram-preserving procedural stochastic texture synthesis (Heitz &amp; Neyret 2018 / Deliot &amp; Heitz 2019).
/// Builds a seamless 1024 × 1024 periodic super-tile from any paintable exemplar without visible grid repetition or contrast loss,
/// automatically snapping offsets to mortar periods when a structured isometric or brick paver lattice is detected.
/// </summary>
public static class StochasticTile
{
    public const int Size = 1024;
    private const int GridCells = 8, CellPx = Size / GridCells, LutSize = 4096;
    private const float OrganicGamma = 1.65f, LatticeGamma = 2.15f;

    private readonly record struct Vertex(int OffX, int OffY, byte Flip);
    private readonly record struct Lattice(int Ax, int Ay, int Bx, int By);

    public static Picture Synthesize(Picture exemplar)
    {
        if (exemplar.Width <= 0 || exemplar.Height <= 0 || exemplar.Pixels.Length < 4)
            return new(Size, Size, new byte[Size * Size * 4]);
        if (IsUniform(exemplar))
            return Solid(exemplar.Pixels.AsSpan(0, 4));

        int side = exemplar.Width >= 512 && exemplar.Height >= 512 ? 512 : 256;
        var (rgb, luma, meanAlpha) = Prepare(exemplar, side);
        var lattice = DetectLattice(luma, side);
        if (lattice is null)
        {
            Devignette(rgb, side);
            if (NeedsToroidalWrap(rgb, side))
                WrapToroidal(rgb, side);
        }

        var (gauss, luts) = Gaussianize(rgb, side * side);
        var vertices = BuildVertices(SeedOf(exemplar), lattice, side - 1);
        float gamma = lattice is null ? OrganicGamma : LatticeGamma;
        bool worldAnchored = lattice is not null;
        byte[] pixels = new byte[Size * Size * 4];
        Parallel.For(0, Size, y => BlendRow(y, vertices, gauss, luts, side, meanAlpha, gamma, worldAnchored, pixels));
        return new(Size, Size, pixels);
    }

    private static bool IsUniform(Picture pic)
    {
        byte b0 = pic.Pixels[0], g0 = pic.Pixels[1], r0 = pic.Pixels[2], a0 = pic.Pixels[3];
        int step = Math.Max(4, pic.Pixels.Length / 4096 & ~3);
        for (int i = step; i <= pic.Pixels.Length - 4; i += step)
            if (pic.Pixels[i] != b0 || pic.Pixels[i + 1] != g0 || pic.Pixels[i + 2] != r0 || pic.Pixels[i + 3] != a0)
                return false;
        for (int i = 0; i < pic.Pixels.Length; i += 4)
            if (pic.Pixels[i] != b0 || pic.Pixels[i + 1] != g0 || pic.Pixels[i + 2] != r0 || pic.Pixels[i + 3] != a0)
                return false;
        return true;
    }

    private static Picture Solid(ReadOnlySpan<byte> bgra)
    {
        byte[] pixels = new byte[Size * Size * 4];
        uint packed = (uint)(bgra[0] | bgra[1] << 8 | bgra[2] << 16 | bgra[3] << 24);
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()).Fill(packed);
        return new(Size, Size, pixels);
    }

    private static (float[][] Rgb, float[] Luma, byte Alpha) Prepare(Picture src, int side)
    {
        int count = side * side;
        float[][] rgb = [new float[count], new float[count], new float[count]];
        float[] luma = new float[count];
        long alphaSum = 0;
        double sumLuma = 0;
        for (int y = 0; y < side; y++)
        {
            int sy = y * src.Height / side;
            for (int x = 0; x < side; x++)
            {
                int sx = x * src.Width / side;
                int si = (sy * src.Width + sx) * 4, di = y * side + x;
                float b = src.Pixels[si], g = src.Pixels[si + 1], r = src.Pixels[si + 2];
                rgb[0][di] = r;
                rgb[1][di] = g;
                rgb[2][di] = b;
                float yVal = 0.25f * r + 0.5f * g + 0.25f * b;
                luma[di] = yVal;
                sumLuma += yVal;
                alphaSum += src.Pixels[si + 3];
            }
        }
        float mean = (float)(sumLuma / count);
        for (int i = 0; i < count; i++)
            luma[i] -= mean;
        return (rgb, luma, (byte)Math.Clamp((alphaSum + count / 2) / count, 0, 255));
    }

    private static Lattice? DetectLattice(float[] luma, int side)
    {
        double energy = 0;
        for (int y = 0; y < side; y += 2)
        {
            int row = y * side;
            for (int x = 0; x < side; x += 2)
                energy += luma[row + x] * (double)luma[row + x];
        }
        if (energy < 16.0)
            return null;
        float invEnergy = (float)(1.0 / energy);

        var isoA = FindPeriodPeak(luma, side, invEnergy, 8, side / 4, k => (2 * k, k));
        var isoB = FindPeriodPeak(luma, side, invEnergy, 8, side / 4, k => (2 * k, -k));
        if (isoA.Corr > 0.36f && isoB.Corr > 0.36f)
            return new(2 * isoA.Step, isoA.Step, 2 * isoB.Step, -isoB.Step);

        var orthoX = FindPeriodPeak(luma, side, invEnergy, 12, side / 3, k => (k, 0));
        var orthoY = FindPeriodPeak(luma, side, invEnergy, 12, side / 3, k => (0, k));
        return orthoX.Corr > 0.38f && orthoY.Corr > 0.38f ? new(orthoX.Step, 0, 0, orthoY.Step) : null;
    }

    private static (int Step, float Corr) FindPeriodPeak(float[] luma, int side, float invEnergy, int minStep, int maxStep,
        Func<int, (int Dx, int Dy)> vector)
    {
        int mask = side - 1;
        bool dipped = false;
        float prev = 1f, curr = Correlation(luma, side, mask, invEnergy, vector(2));
        (int Step, float Corr) best = (0, 0f);
        for (int k = 4; k <= maxStep; k += 2)
        {
            float next = Correlation(luma, side, mask, invEnergy, vector(k));
            if (curr < 0.18f)
                dipped = true;
            if (dipped && k - 2 >= minStep && curr >= prev && curr >= next && curr > best.Corr)
                best = (k - 2, curr);
            prev = curr;
            curr = next;
        }
        return best;
    }

    private static float Correlation(float[] luma, int side, int mask, float invEnergy, (int Dx, int Dy) delta)
    {
        double sum = 0;
        for (int y = 0; y < side; y += 2)
        {
            int y2 = y + delta.Dy & mask;
            int row1 = y * side, row2 = y2 * side;
            for (int x = 0; x < side; x += 2)
                sum += luma[row1 + x] * (double)luma[row2 + (x + delta.Dx & mask)];
        }
        return (float)(sum * invEnergy);
    }

    private static void Devignette(float[][] rgb, int side)
    {
        const int Grid = 8;
        int cell = side / Grid;
        for (int c = 0; c < 3; c++)
        {
            var chan = rgb[c];
            float[] coarse = new float[Grid * Grid];
            double total = 0;
            for (int gy = 0; gy < Grid; gy++)
                for (int gx = 0; gx < Grid; gx++)
                {
                    double sum = 0;
                    for (int y = 0; y < cell; y++)
                        for (int x = 0; x < cell; x++)
                            sum += chan[(gy * cell + y) * side + gx * cell + x];
                    float avg = (float)(sum / (cell * cell));
                    coarse[gy * Grid + gx] = avg;
                    total += avg;
                }
            ApplyMacroCorrection(chan, side, coarse, Grid, (float)(total / (Grid * Grid)));
        }
    }

    private static void ApplyMacroCorrection(float[] chan, int side, float[] coarse, int grid, float mean)
    {
        float min = coarse[0], max = coarse[0];
        for (int i = 1; i < coarse.Length; i++)
            (min, max) = (MathF.Min(min, coarse[i]), MathF.Max(max, coarse[i]));
        if (max - min < 8f)
            return;
        int mask = grid - 1;
        float scale = (float)grid / side;
        for (int y = 0; y < side; y++)
        {
            float gy = (y + 0.5f) * scale - 0.5f;
            int y0 = (int)MathF.Floor(gy);
            float fy = gy - y0;
            int r0 = (y0 & mask) * grid, r1 = (y0 + 1 & mask) * grid;
            for (int x = 0; x < side; x++)
            {
                float gx = (x + 0.5f) * scale - 0.5f;
                int x0 = (int)MathF.Floor(gx);
                float fx = gx - x0;
                int c0 = x0 & mask, c1 = x0 + 1 & mask;
                float low = (coarse[r0 + c0] * (1f - fx) + coarse[r0 + c1] * fx) * (1f - fy)
                    + (coarse[r1 + c0] * (1f - fx) + coarse[r1 + c1] * fx) * fy;
                chan[y * side + x] = Math.Clamp(chan[y * side + x] - 0.65f * (low - mean), 0f, 255f);
            }
        }
    }

    private static bool NeedsToroidalWrap(float[][] rgb, int side)
    {
        double seam = 0, inner = 0;
        for (int c = 0; c < 3; c++)
        {
            var ch = rgb[c];
            for (int i = 0; i < side; i++)
            {
                seam += MathF.Abs(ch[i * side] - ch[i * side + side - 1]) + MathF.Abs(ch[i] - ch[(side - 1) * side + i]);
                inner += MathF.Abs(ch[i * side + side / 2] - ch[i * side + side / 2 - 1])
                    + MathF.Abs(ch[side / 2 * side + i] - ch[(side / 2 - 1) * side + i]);
            }
        }
        double norm = 6.0 * side;
        return seam / norm > 1.75 * (inner / norm) + 5.0;
    }

    private static void WrapToroidal(float[][] rgb, int side)
    {
        int half = side / 2;
        float[] weight = new float[side];
        for (int i = 0; i < side; i++)
        {
            float t = -1f + 2f * i / side;
            float w = Math.Clamp((1f - MathF.Abs(t)) / 0.36f, 0f, 1f);
            weight[i] = 0.5f - 0.5f * MathF.Cos(MathF.PI * w);
        }
        for (int c = 0; c < 3; c++)
        {
            float[] src = (float[])rgb[c].Clone(), dst = rgb[c];
            for (int y = 0; y < side; y++)
            {
                float wy = weight[y];
                int sy = (y + half) % side;
                for (int x = 0; x < side; x++)
                {
                    float wx = weight[x];
                    int sx = (x + half) % side;
                    dst[y * side + x] = src[y * side + x] * (wx * wy)
                        + src[y * side + sx] * ((1f - wx) * wy)
                        + src[sy * side + x] * (wx * (1f - wy))
                        + src[sy * side + sx] * ((1f - wx) * (1f - wy));
                }
            }
        }
    }

    private static (float[][] Gauss, float[][] Luts) Gaussianize(float[][] rgb, int count)
    {
        float[][] ycocg = [new float[count], new float[count], new float[count]];
        for (int i = 0; i < count; i++)
        {
            float r = rgb[0][i], g = rgb[1][i], b = rgb[2][i];
            ycocg[0][i] = 0.25f * r + 0.5f * g + 0.25f * b;
            ycocg[1][i] = 0.5f * r - 0.5f * b;
            ycocg[2][i] = -0.25f * r + 0.5f * g - 0.25f * b;
        }
        float[][] gauss = [new float[count], new float[count], new float[count]];
        float[][] luts = [new float[LutSize], new float[LutSize], new float[LutSize]];
        int[] order = new int[count];
        float sqrt2 = MathF.Sqrt(2f);
        for (int c = 0; c < 3; c++)
        {
            float[] sorted = (float[])ycocg[c].Clone();
            for (int i = 0; i < count; i++)
                order[i] = i;
            Array.Sort(sorted, order);
            if (sorted[^1] - sorted[0] < 0.25f)
            {
                Array.Fill(luts[c], sorted[count / 2]);
                continue;
            }
            for (int k = 0; k < LutSize; k++)
                luts[c][k] = sorted[Math.Clamp((int)MathF.Round(k * (count - 1f) / (LutSize - 1f)), 0, count - 1)];
            for (int rank = 0; rank < count; rank++)
                gauss[c][order[rank]] = sqrt2 * ErfInv(2f * ((rank + 0.5f) / count) - 1f);
        }
        return (gauss, luts);
    }

    private static Vertex[] BuildVertices(uint seed, Lattice? lattice, int mask)
    {
        var vertices = new Vertex[GridCells * GridCells];
        for (int hy = 0; hy < GridCells; hy++)
            for (int hx = 0; hx < GridCells; hx++)
            {
                uint h1 = Hash((uint)hx, (uint)hy, seed);
                uint h2 = h1 * 1664525u + 1013904223u;
                uint h3 = h2 * 22695477u + 1u;
                if (lattice is { } lat)
                {
                    int m = (int)(h1 & 15), n = (int)(h2 >> 16 & 15);
                    vertices[hy * GridCells + hx] = new(m * lat.Ax + n * lat.Bx & mask, m * lat.Ay + n * lat.By & mask, 0);
                }
                else
                {
                    vertices[hy * GridCells + hx] = new((int)(h1 & (uint)mask), (int)(h2 >> 16 & (uint)mask), (byte)(h3 >> 24 & 3));
                }
            }
        return vertices;
    }

    private static void BlendRow(int y, Vertex[] vertices, float[][] gauss, float[][] luts, int side, byte alpha, float gamma,
        bool worldAnchored, byte[] output)
    {
        int mask = side - 1, shift = side == 512 ? 9 : 8;
        float gv = y * (1f / CellPx);
        int j0 = (int)MathF.Floor(gv);
        float fv = gv - j0, invSqrt2 = 1f / MathF.Sqrt(2f);
        int rowOut = y * Size * 4;

        for (int x = 0; x < Size; x++)
        {
            float gu = x * (1f / CellPx) - 0.5f * gv;
            int i0 = (int)MathF.Floor(gu);
            float fu = gu - i0;
            bool lower = fu + fv < 1f;

            int v1x = lower ? i0 : i0 + 1, v1y = lower ? j0 : j0 + 1;
            float w1 = MathF.Pow(MathF.Max(0f, lower ? 1f - fu - fv : fu + fv - 1f), gamma);
            float w2 = MathF.Pow(MathF.Max(0f, lower ? fu : 1f - fv), gamma);
            float w3 = MathF.Pow(MathF.Max(0f, lower ? fv : 1f - fu), gamma);
            float invNorm = 1f / (MathF.Sqrt(w1 * w1 + w2 * w2 + w3 * w3) + 1e-6f);

            int idx1 = SampleIndex(x, y, v1x, v1y, vertices, mask, shift, worldAnchored);
            int idx2 = SampleIndex(x, y, i0 + 1, j0, vertices, mask, shift, worldAnchored);
            int idx3 = SampleIndex(x, y, i0, j0 + 1, vertices, mask, shift, worldAnchored);

            float yCh = Unmap((w1 * gauss[0][idx1] + w2 * gauss[0][idx2] + w3 * gauss[0][idx3]) * invNorm, invSqrt2, luts[0]);
            float co = Unmap((w1 * gauss[1][idx1] + w2 * gauss[1][idx2] + w3 * gauss[1][idx3]) * invNorm, invSqrt2, luts[1]);
            float cg = Unmap((w1 * gauss[2][idx1] + w2 * gauss[2][idx2] + w3 * gauss[2][idx3]) * invNorm, invSqrt2, luts[2]);

            float tmp = yCh - cg;
            int o = rowOut + x * 4;
            output[o] = (byte)Math.Clamp((int)MathF.Round(tmp - co), 0, 255);
            output[o + 1] = (byte)Math.Clamp((int)MathF.Round(yCh + cg), 0, 255);
            output[o + 2] = (byte)Math.Clamp((int)MathF.Round(tmp + co), 0, 255);
            output[o + 3] = alpha;
        }
    }

    private static int SampleIndex(int x, int y, int vx, int vy, Vertex[] vertices, int mask, int shift, bool worldAnchored)
    {
        int hy = vy & (GridCells - 1);
        int qy = (vy - hy) >> 3;
        int hx = (vx + qy * (GridCells / 2)) & (GridCells - 1);
        var v = vertices[hy * GridCells + hx];
        if (worldAnchored)
            return (((y + v.OffY) & mask) << shift) | ((x + v.OffX) & mask);
        int dx = x - (vx * CellPx + vy * (CellPx / 2));
        int dy = y - vy * CellPx;
        if ((v.Flip & 1) != 0)
            dx = -dx;
        if ((v.Flip & 2) != 0)
            dy = -dy;
        return (((dy + v.OffY) & mask) << shift) | ((dx + v.OffX) & mask);
    }

    private static float Unmap(float g, float invSqrt2, float[] lut)
    {
        float u = 0.5f * (1f + Erf(g * invSqrt2));
        float pos = Math.Clamp(u * (LutSize - 1), 0f, LutSize - 1.001f);
        int i0 = (int)pos;
        float frac = pos - i0;
        return lut[i0] * (1f - frac) + lut[i0 + 1] * frac;
    }

    private static uint SeedOf(Picture pic)
    {
        uint hash = 2166136261u ^ (uint)pic.Width * 16777619u ^ (uint)pic.Height;
        int step = Math.Max(1, pic.Pixels.Length / 256);
        for (int i = 0; i < pic.Pixels.Length; i += step)
            hash = (hash ^ pic.Pixels[i]) * 16777619u;
        return hash;
    }

    private static uint Hash(uint x, uint y, uint seed)
    {
        uint h = x * 73856093u ^ y * 19349663u ^ seed * 83492791u;
        h = (h ^ h >> 16) * 0x85EBCA6Bu;
        h = (h ^ h >> 13) * 0xC2B2AE35u;
        return h ^ h >> 16;
    }

    private static float Erf(float x)
    {
        const float A = 0.147f;
        float x2 = x * x, ax2 = A * x2;
        float term = Math.Clamp(x2 * (4f / MathF.PI + ax2) / (1f + ax2), 0f, 80f);
        return MathF.CopySign(MathF.Sqrt(MathF.Max(0f, 1f - MathF.Exp(-term))), x);
    }

    private static float ErfInv(float y)
    {
        const float A = 0.147f;
        y = Math.Clamp(y, -0.999999f, 0.999999f);
        float ln = MathF.Log(1f - y * y);
        float t1 = 2f / (MathF.PI * A) + 0.5f * ln;
        float inside = MathF.Max(0f, t1 * t1 - ln / A);
        return MathF.CopySign(MathF.Sqrt(MathF.Max(0f, MathF.Sqrt(inside) - t1)), y);
    }
}
