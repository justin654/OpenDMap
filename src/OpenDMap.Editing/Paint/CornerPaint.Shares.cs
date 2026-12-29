using OpenDMap.Formats;

namespace OpenDMap.Editing;

public static partial class CornerPaint
{
    /// <summary>
    /// How much of a part with these corners is seen at a place of the block, 0 to 4 each way: each square of 64 pixels is cut from its
    /// lower left to its upper right corner.
    /// </summary>
    public static float Share(uint bits, float u, float v)
    {
        int x = Math.Clamp((int)u, 0, Steps - 1), y = Math.Clamp((int)v, 0, Steps - 1);
        float across = u - x, down = v - y;
        return across + down <= 1 ? At(0, 0) * (1 - across - down) + At(1, 0) * across + At(0, 1) * down
            : At(1, 1) * (across + down - 1) + At(0, 1) * (1 - across) + At(1, 0) * (1 - down);

        float At(int right, int below) => bits >> (x + right + (y + below) * Side) & 1;
    }

    /// <summary>The bits of the four corners of a square of 64 pixels: upper left, upper right, lower left, lower right.</summary>
    internal static int Square(uint bits, int x, int y) => (int)(bits >> (x + y * Side) & 3 | (bits >> (x + (y + 1) * Side) & 3) << 2);

    /// <summary>For each kind of <see cref="Square"/> the <see cref="Share"/> of its 64 x 64 pixels.</summary>
    internal static readonly float[][] Shares = [.. Enumerable.Range(0, 16).Select(SharesOf)];

    /// <summary>The same with the sides of the squares halved 0 to 4 times.</summary>
    internal static readonly float[][][] SmallShares =
        [.. Enumerable.Range(0, 5).Select(halves => Shares.Select(shares => Means(shares, halves)).ToArray())];

    private static float[] SharesOf(int square)
    {
        // as the first square of a block
        uint bits = (uint)(square & 3 | square >> 2 << Side);
        float[] shares = new float[Apart * Apart];
        for (int i = 0; i < shares.Length; i++)
            shares[i] = Share(bits, (i % Apart + 0.5f) / Apart, (i / Apart + 0.5f) / Apart);
        return shares;
    }

    private static float[] Means(float[] shares, int halves)
    {
        if (halves == 0)
            return shares;
        int step = 1 << halves, side = Apart >> halves;
        float[] means = new float[side * side];
        for (int i = 0; i < means.Length; i++)
        {
            double sum = 0;
            for (int y = i / side * step; y < (i / side + 1) * step; y++)
                for (int x = i % side * step; x < (i % side + 1) * step; x++)
                    sum += shares[y * Apart + x];
            means[i] = (float)(sum / (step * step));
        }
        return means;
    }

    internal static void Cover(uint bits, Span<byte> to)
    {
        for (int y = 0; y < PaintPlane.Size; y++)
            for (int x = 0; x < PaintPlane.Size; x += Apart)
            {
                var shares = Shares[Square(bits, x / Apart, y / Apart)].AsSpan(y % Apart * Apart, Apart);
                for (int i = 0; i < Apart; i++)
                    to[y * PaintPlane.Size + x + i] = (byte)(shares[i] * 255 + 0.5f);
            }
    }

    /// <summary>The first part of a block is seen wherever any part is painted; seen in the game.</summary>
    public static uint FirstBits(ReadOnlySpan<PaintedPart> parts)
    {
        uint bits = 0;
        foreach (var part in parts)
            bits |= part.Corners;
        return bits & AllCorners;
    }
}
