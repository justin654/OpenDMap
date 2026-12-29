using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.Intrinsics;

namespace OpenDMap.Formats;

/// <summary>
/// Writes .dds pictures as the clients have them. Each block of 4 x 4 pixels holds two colours, and for each pixel one of them or
/// of the two shades between.
/// </summary>
public static class DdsWriter
{
    /// <summary>DXT1 if every alpha is 255, else DXT3; without smaller copies.</summary>
    public static byte[] Write(Picture picture)
    {
        var (width, height, pixels) = picture;
        bool opaque = true;
        for (int i = 3; i < pixels.Length && opaque; i += 4)
            opaque = pixels[i] == 255;
        int columns = (width + 3) / 4, rows = (height + 3) / 4, size = opaque ? 8 : 16;
        byte[] data = new byte[128 + columns * rows * size];
        "DDS "u8.CopyTo(data);
        (opaque ? "DXT1"u8 : "DXT3"u8).CopyTo(data.AsSpan(84));
        // as in the game's own files
        Put(4, 124); // the size of the header
        Put(8, 0x1007); // which of its fields are set
        Put(12, height);
        Put(16, width);
        Put(76, 32); // the size of the pixel format in it
        Put(80, 4); // packed, of the kind above
        Put(108, 0x1000); // a texture
        if (columns * rows > 128 * 128)
            Parallel.For(0, rows, WriteRow);
        else // a piece of ground: the baker makes many of them side by side already
            for (int row = 0; row < rows; row++)
                WriteRow(row);
        return data;

        void Put(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);

        void WriteRow(int row)
        {
            Span<Vector3> block = stackalloc Vector3[16];
            for (int column = 0; column < columns; column++)
            {
                ulong alpha = 0;
                uint seen = 0;
                for (int i = 0; i < 16; i++)
                {
                    // a block that hangs over the edge repeats the last pixels
                    int at = (Math.Min(row * 4 + i / 4, height - 1) * width + Math.Min(column * 4 + i % 4, width - 1)) * 4;
                    block[i] = new(pixels[at], pixels[at + 1], pixels[at + 2]);
                    int strength = (pixels[at + 3] + 8) / 17;
                    alpha |= (ulong)strength << (i * 4);
                    seen |= strength > 0 ? 1u << i : 0;
                }
                var to = data.AsSpan(128 + (row * columns + column) * size, size);
                if (!opaque)
                    BinaryPrimitives.WriteUInt64LittleEndian(to, alpha);
                // the colours of clear pixels don't matter, so the others get the two that suit them
                var pair = BestPair(block, seen == 0 ? 0xFFFF : seen);
                BinaryPrimitives.WriteUInt16LittleEndian(to[^8..], pair.First);
                BinaryPrimitives.WriteUInt16LittleEndian(to[^6..], pair.Second);
                BinaryPrimitives.WriteUInt32LittleEndian(to[^4..], pair.Picks);
            }
        }
    }

    /// <summary>
    /// Two colours of a block, 5, 6 and 5 bits each, with the best pick for every pixel and the squared error that is left. The first
    /// is never the smaller one: then DXT1 has four shades and none is clear.
    /// </summary>
    private readonly record struct Pair(float Error, ushort First, ushort Second, uint Picks);

    /// <param name="seen">One bit for each pixel that counts, in all functions here.</param>
    private static Pair BestPair(ReadOnlySpan<Vector3> block, uint seen)
    {
        var (mean, range) = MeanOf(block, seen);
        var (low, high) = FarthestApart(block, seen, mean);
        var best = Picked(block, seen, Pack(high), Pack(low));
        for (int round = 0; round < 2 && best.Error > 0; round++)
        {
            var (first, second) = Better(block, seen, best);
            var next = Picked(block, seen, first, second);
            if (next.Error >= best.Error)
                break;
            best = next;
        }
        if (range > 8 || best.Error == 0)
            return best;
        // less than a step of 5 bits between all of them: a shade between two colours is often nearer than any colour
        var (blue, green, red) = (Steps5[(int)(mean.X + .5f)], Steps6[(int)(mean.Y + .5f)], Steps5[(int)(mean.Z + .5f)]);
        var flat = Picked(block, seen, (ushort)(red.First << 11 | green.First << 5 | blue.First),
            (ushort)(red.Second << 11 | green.Second << 5 | blue.Second));
        return flat.Error < best.Error ? flat : best;
    }

    /// <summary>The mean colour, and the largest difference in one of the three strengths.</summary>
    private static (Vector3 Mean, int Range) MeanOf(ReadOnlySpan<Vector3> block, uint seen)
    {
        Vector3 sum = default, least = new(255), most = default;
        for (int i = 0; i < 16; i++)
            if ((seen >> i & 1) != 0)
            {
                sum += block[i];
                least = Vector3.Min(least, block[i]);
                most = Vector3.Max(most, block[i]);
            }
        var wide = most - least;
        return (sum / BitOperations.PopCount(seen), (int)Math.Max(wide.X, Math.Max(wide.Y, wide.Z)));
    }

    /// <summary>The two pixels that lie farthest apart along the direction in which the colours of a block differ most.</summary>
    private static (Vector3 Low, Vector3 High) FarthestApart(ReadOnlySpan<Vector3> block, uint seen, Vector3 mean)
    {
        // the main axis of the colours: their covariance, applied again and again to its longest column
        Vector3 x = default, y = default, z = default;
        for (int i = 0; i < 16; i++)
            if ((seen >> i & 1) != 0)
            {
                var off = block[i] - mean;
                x += off * off.X;
                y += off * off.Y;
                z += off * off.Z;
            }
        var along = x.X >= y.Y && x.X >= z.Z ? x : y.Y >= z.Z ? y : z;
        for (int n = 0; n < 4 && along != default; n++)
        {
            along /= along.Length();
            along = x * along.X + y * along.Y + z * along.Z;
        }

        float low = float.MaxValue, high = float.MinValue;
        Vector3 lowest = mean, highest = mean;
        for (int i = 0; i < 16; i++)
            if ((seen >> i & 1) != 0)
            {
                float place = Vector3.Dot(block[i], along);
                if (place < low)
                {
                    low = place;
                    lowest = block[i];
                }
                if (place > high)
                {
                    high = place;
                    highest = block[i];
                }
            }
        return (lowest, highest);
    }

    /// <summary>The two colours that fit the picks of a pair best, by least squares.</summary>
    private static (ushort First, ushort Second) Better(ReadOnlySpan<Vector3> block, uint seen, Pair pair)
    {
        ReadOnlySpan<float> shares = [1, 0, 2 / 3f, 1 / 3f]; // of the first colour in each of the four shades
        float firsts = 0, mixed = 0, seconds = 0;
        Vector3 first = default, second = default;
        for (int i = 0; i < 16; i++)
            if ((seen >> i & 1) != 0)
            {
                float share = shares[(int)(pair.Picks >> (i * 2) & 3)], other = 1 - share;
                firsts += share * share;
                mixed += share * other;
                seconds += other * other;
                first += share * block[i];
                second += other * block[i];
            }
        float whole = firsts * seconds - mixed * mixed;
        if (whole < 1e-3f)
            return (pair.First, pair.Second);
        return (Pack((first * seconds - second * mixed) / whole), Pack((second * firsts - first * mixed) / whole));
    }

    /// <summary>These two colours with the nearest of their four shades for each pixel.</summary>
    private static Pair Picked(ReadOnlySpan<Vector3> block, uint seen, ushort first, ushort second)
    {
        if (first < second)
            (first, second) = (second, first);
        var blues = Shades(first & 31, second & 31, 5);
        var greens = Shades(first >> 5 & 63, second >> 5 & 63, 6);
        var reds = Shades(first >> 11, second >> 11, 5);
        float error = 0;
        uint picks = 0;
        for (int i = 0; i < 16; i++)
        {
            Vector4 blue = new Vector4(block[i].X) - blues, green = new Vector4(block[i].Y) - greens;
            var red = new Vector4(block[i].Z) - reds;
            var off = blue * blue + green * green + red * red; // whole numbers, small enough to be exact
            float least = Math.Min(Math.Min(off.X, off.Y), Math.Min(off.Z, off.W));
            // the first of those as near; so with two equal colours, where DXT1 has a clear one as its fourth, always 0
            uint nearest = Vector128.Equals(off.AsVector128(), Vector128.Create(least)).ExtractMostSignificantBits();
            picks |= (uint)BitOperations.TrailingZeroCount(nearest) << (i * 2);
            if ((seen >> i & 1) != 0)
                error += least;
        }
        return new(error, first, second, picks);
    }

    /// <summary>One strength of the two colours and of the two shades between them, in the order of the picks.</summary>
    private static Vector4 Shades(int first, int second, int bits)
    {
        first = DxtBlock.Widened(first, bits);
        second = DxtBlock.Widened(second, bits);
        return new(first, second, (2 * first + second + 1) / 3, (first + 2 * second + 1) / 3);
    }

    private static ushort Pack(Vector3 colour)
    {
        var steps = Vector3.Clamp(colour, default, new(255)) * new Vector3(31 / 255f, 63 / 255f, 31 / 255f) + new Vector3(.5f);
        return (ushort)((int)steps.Z << 11 | (int)steps.Y << 5 | (int)steps.X);
    }

    /// <summary>
    /// For each of the 256 strengths two steps of 5 or 6 bits that are close together, whose shade at a third of the way from the
    /// first to the second comes nearest to it.
    /// </summary>
    private static readonly (int First, int Second)[] Steps5 = Steps(5), Steps6 = Steps(6);

    private static (int First, int Second)[] Steps(int bits)
    {
        var steps = new (int First, int Second)[256];
        for (int strength = 0; strength < steps.Length; strength++)
        {
            int least = int.MaxValue;
            for (int first = 0; first < 1 << bits; first++)
                for (int second = Math.Max(0, first - 2); second < Math.Min(1 << bits, Math.Max(0, first - 2) + 5); second++)
                {
                    int shade = (2 * DxtBlock.Widened(first, bits) + DxtBlock.Widened(second, bits) + 1) / 3;
                    int error = Math.Abs(shade - strength) * 8 + Math.Abs(first - second);
                    if (error < least)
                    {
                        least = error;
                        steps[strength] = (first, second);
                    }
                }
        }
        return steps;
    }
}
