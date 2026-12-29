using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OpenDMap.Formats;

/// <summary>
/// 4 x 4 pixels of a packed .dds: in DXT3 and DXT5 first the alpha, then two colours and for each pixel a pick of 2 bits: one of the
/// two, or a shade between them.
/// </summary>
internal static class DxtBlock
{
    /// <summary>1, 3 or 5, and the bytes of a block.</summary>
    public static (int Format, int Size) KindOf(ReadOnlySpan<byte> kind, string name) => Encoding.ASCII.GetString(kind) switch
    {
        "DXT1" => (1, 8),
        "DXT2" or "DXT3" => (3, 16),
        "DXT4" or "DXT5" => (5, 16),
        var other => throw new GameFileException($"{name}: .dds pictures of kind {other} are not supported."),
    };

    /// <summary>A strength of 5 or 6 bits as one from 0 to 255.</summary>
    public static int Widened(int strength, int bits) => strength << (8 - bits) | strength >> (2 * bits - 8);

    public static void Decode(ReadOnlySpan<byte> data, int format, Span<byte> output)
    {
        Span<byte> palette = stackalloc byte[16];
        uint picks = Colours(data, format, palette);
        for (int i = 0; i < 16; i++)
            palette.Slice((int)(picks >> (i * 2) & 3) * 4, 4).CopyTo(output[(i * 4)..]);
        if (format == 1)
            return;
        Span<byte> alphas = stackalloc byte[16];
        Alphas(data, format, alphas);
        for (int i = 0; i < 16; i++)
            output[i * 4 + 3] = alphas[i];
    }

    /// <summary>The mean of the 16 pixels as one pixel; the clearer one is, the less its colour counts.</summary>
    /// <remarks>
    /// Works on the two colours instead of the 16 pixels: it is enough to know how much each of them has in the whole block.
    /// </remarks>
    public static void Mean(ReadOnlySpan<byte> data, int format, Span<byte> pixel)
    {
        ulong colours = BinaryPrimitives.ReadUInt64LittleEndian(format == 1 ? data : data[8..]);
        int first = (int)colours & 0xFFFF, second = (int)(colours >> 16) & 0xFFFF;
        uint picks = (uint)(colours >> 32);
        bool opaque = format == 1 || format == 3 && BinaryPrimitives.ReadUInt64LittleEndian(data) == ulong.MaxValue;
        var (one, two, nearOne, nearTwo) = opaque ? Counts(picks) : AlphaSums(data, format, picks);
        // with only one shade between the two colours, the fourth pick is clear
        bool four = format != 1 || first > second;
        int firsts = four ? 3 * one + 2 * nearOne + nearTwo : 2 * one + nearOne;
        int seconds = four ? 3 * two + nearOne + 2 * nearTwo : 2 * two + nearOne;
        int both = firsts + seconds, whole = 16 * (opaque ? 1 : 255) * (four ? 3 : 2);
        if (both == 0)
        {
            pixel[..4].Clear();
            return;
        }
        pixel[0] = Channel(Widened(first & 31, 5), Widened(second & 31, 5));
        pixel[1] = Channel(Widened(first >> 5 & 63, 6), Widened(second >> 5 & 63, 6));
        pixel[2] = Channel(Widened(first >> 11, 5), Widened(second >> 11, 5));
        pixel[3] = both == whole ? (byte)255 : (byte)((both * 255 + whole / 2) / whole);

        byte Channel(int ofFirst, int ofSecond) =>
            (byte)(((uint)firsts * (uint)ofFirst + (uint)seconds * (uint)ofSecond + (uint)both / 2) / (uint)both);
    }

    /// <summary>How many pixels have each of the four picks.</summary>
    private static (int One, int Two, int NearOne, int NearTwo) Counts(uint picks)
    {
        uint low = picks & 0x55555555, high = picks >> 1 & 0x55555555;
        int three = BitOperations.PopCount(low & high);
        int two = BitOperations.PopCount(low) - three, nearOne = BitOperations.PopCount(high) - three;
        return (16 - two - nearOne - three, two, nearOne, three);
    }

    /// <summary>The alphas of the pixels with each of the four picks, summed.</summary>
    private static (int One, int Two, int NearOne, int NearTwo) AlphaSums(ReadOnlySpan<byte> data, int format, uint picks)
    {
        Span<byte> alphas = stackalloc byte[16];
        Alphas(data, format, alphas);
        Span<int> sums = stackalloc int[4];
        sums.Clear();
        for (int i = 0; i < alphas.Length; i++)
            sums[(int)(picks >> (i * 2) & 3)] += alphas[i];
        return (sums[0], sums[1], sums[2], sums[3]);
    }

    /// <summary>Puts the four colours of the block into the palette, each as a pixel. Gives the picks.</summary>
    private static uint Colours(ReadOnlySpan<byte> data, int format, Span<byte> palette)
    {
        var colour = format == 1 ? data : data[8..];
        ushort first = BinaryPrimitives.ReadUInt16LittleEndian(colour), second = BinaryPrimitives.ReadUInt16LittleEndian(colour[2..]);
        Expand(first, palette);
        Expand(second, palette[4..]);
        bool four = format != 1 || first > second;
        for (int i = 0; i < 3; i++)
        {
            int one = palette[i], two = palette[4 + i];
            palette[8 + i] = (byte)(four ? (2 * one + two + 1) / 3 : (one + two) / 2);
            palette[12 + i] = (byte)(four ? (one + 2 * two + 1) / 3 : 0);
        }
        palette[11] = 255;
        palette[15] = (byte)(four ? 255 : 0);
        return BinaryPrimitives.ReadUInt32LittleEndian(colour[4..]);
    }

    private static void Alphas(ReadOnlySpan<byte> data, int format, Span<byte> alphas)
    {
        ulong bits = BinaryPrimitives.ReadUInt64LittleEndian(data);
        if (format == 3)
        {
            for (int i = 0; i < 16; i++)
                alphas[i] = (byte)((bits >> (i * 4) & 15) * 17);
            return;
        }
        int first = data[0], second = data[1];
        for (int i = 0; i < 16; i++)
        {
            int pick = (int)(bits >> (16 + i * 3) & 7);
            alphas[i] = (byte)(pick == 0 ? first : pick == 1 ? second
                : first > second ? ((8 - pick) * first + (pick - 1) * second + 3) / 7
                : pick == 6 ? 0 : pick == 7 ? 255 : ((6 - pick) * first + (pick - 1) * second + 2) / 5);
        }
    }

    private static void Expand(ushort colour, Span<byte> pixel)
    {
        pixel[0] = (byte)Widened(colour & 31, 5);
        pixel[1] = (byte)Widened(colour >> 5 & 63, 6);
        pixel[2] = (byte)Widened(colour >> 11, 5);
        pixel[3] = 255;
    }
}
