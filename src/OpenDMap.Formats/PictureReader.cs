using System.Buffers.Binary;
using System.Numerics;

namespace OpenDMap.Formats;

/// <summary>Pixels as blue, green, red, alpha; the colours are not multiplied by the alpha.</summary>
public sealed record Picture(int Width, int Height, byte[] Pixels);

/// <summary>Reads the two picture formats the usual libraries don't: .dds and .tga.</summary>
public static class PictureReader
{
    private const int MaxSide = 16384;

    /// <summary>Refuses sizes that only a damaged file has, before anything is made from them.</summary>
    public static (int Width, int Height) Possible(int width, int height, string name) =>
        width is >= 1 and <= MaxSide && height is >= 1 and <= MaxSide ? (width, height)
            : throw new GameFileException($"{name}: a picture of {width} x {height} is not possible.");

    public static bool IsDds(ReadOnlySpan<byte> data) => data.StartsWith("DDS "u8);

    public static (int Width, int Height) DdsSize(ReadOnlySpan<byte> data, string name = "picture")
    {
        if (data.Length < 128 || !IsDds(data))
            throw new GameFileException($"{name}: it is not a .dds picture.");
        return Possible(BinaryPrimitives.ReadInt32LittleEndian(data[16..]), BinaryPrimitives.ReadInt32LittleEndian(data[12..]), name);
    }

    public static Picture ReadDds(ReadOnlySpan<byte> data, string name = "picture")
    {
        var (width, height) = DdsSize(data, name);
        return ReadDds(data, 0, 0, width, height, name);
    }

    /// <summary>
    /// A .dds or .tga, its sides halved as often as <paramref name="halves"/> says. A quarter and smaller is quick for a packed
    /// .dds: one block of it makes one pixel.
    /// </summary>
    public static Picture Read(ReadOnlySpan<byte> data, string name, int halves = 0)
    {
        if (!IsDds(data))
            return Halved(ReadTga(data, name), halves);
        if (halves >= 2 && Quarter(data, name) is { } quarter)
            return Halved(quarter, halves - 2);
        return Halved(ReadDds(data, name), halves);
    }

    /// <summary>Each pixel is the mean of a square of the picture; the clearer a pixel, the less its colour counts.</summary>
    public static Picture Halved(Picture picture, int halves)
    {
        if (halves == 0)
            return picture;
        int width = Math.Max(1, picture.Width >> halves), height = Math.Max(1, picture.Height >> halves);
        int wide = Math.Min(1 << halves, picture.Width), high = Math.Min(1 << halves, picture.Height);
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            int blue = 0, green = 0, red = 0, alpha = 0;
            for (int y = 0; y < high; y++)
            {
                var line = picture.Pixels.AsSpan(((((i / width) << halves) + y) * picture.Width + (i % width << halves)) * 4, wide * 4);
                for (int x = 0; x < line.Length; x += 4)
                {
                    int strength = line[x + 3];
                    blue += line[x] * strength;
                    green += line[x + 1] * strength;
                    red += line[x + 2] * strength;
                    alpha += strength;
                }
            }
            if (alpha == 0)
                continue;
            pixels[i * 4] = (byte)((blue + alpha / 2) / alpha);
            pixels[i * 4 + 1] = (byte)((green + alpha / 2) / alpha);
            pixels[i * 4 + 2] = (byte)((red + alpha / 2) / alpha);
            pixels[i * 4 + 3] = (byte)((alpha + wide * high / 2) / (wide * high));
        }
        return new(width, height, pixels);
    }

    /// <summary>A quarter of the size of a packed .dds. Null if it isn't packed or is smaller than one block.</summary>
    private static Picture? Quarter(ReadOnlySpan<byte> data, string name)
    {
        var (allWide, allHigh) = DdsSize(data, name);
        if (!IsPacked(data) || allWide < 4 || allHigh < 4)
            return null;
        var (format, size) = DxtBlock.KindOf(data.Slice(84, 4), name);
        int width = allWide / 4, height = allHigh / 4, columns = (allWide + 3) / 4;
        var blocks = data[128..];
        if ((long)columns * ((allHigh + 3) / 4) * size > blocks.Length)
            throw CutOff(name);
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
            DxtBlock.Mean(blocks.Slice((i / width * columns + i % width) * size, size), format, pixels.AsSpan(i * 4, 4));
        return new(width, height, pixels);
    }

    /// <summary>Only a part of it, without decoding the rest. The part must lie inside.</summary>
    public static Picture ReadDds(ReadOnlySpan<byte> data, int x, int y, int width, int height, string name = "picture")
    {
        var (allWide, allHigh) = DdsSize(data, name);
        if (x < 0 || y < 0 || width < 1 || height < 1 || width > allWide - x || height > allHigh - y)
            throw new ArgumentException($"{width} x {height} pixels at {x}, {y} are not a part of {allWide} x {allHigh}.");
        byte[] pixels = new byte[width * height * 4];
        if (IsPacked(data))
            ReadBlocks(data, x, y, width, height, pixels, name);
        else
            ReadPlain(data, x, y, width, height, pixels, name);
        return new(width, height, pixels);
    }

    private static bool IsPacked(ReadOnlySpan<byte> dds) => (dds[80] & 4) != 0;

    private static GameFileException CutOff(string name) => new($"{name}: the picture is cut off.");

    private static void ReadBlocks(ReadOnlySpan<byte> data, int x, int y, int width, int height, Span<byte> pixels, string name)
    {
        var (allWide, allHigh) = DdsSize(data, name);
        var (format, blockSize) = DxtBlock.KindOf(data.Slice(84, 4), name);
        var blocks = data[128..];
        int columns = (allWide + 3) / 4, rows = (allHigh + 3) / 4;
        if ((long)columns * rows * blockSize > blocks.Length)
            throw CutOff(name);
        Span<byte> block = stackalloc byte[64];
        for (int row = y / 4; row * 4 < y + height; row++)
            for (int column = x / 4; column * 4 < x + width; column++)
            {
                DxtBlock.Decode(blocks.Slice((row * columns + column) * blockSize, blockSize), format, block);
                int left = Math.Max(x, column * 4), wide = Math.Min(x + width, column * 4 + 4) - left;
                for (int line = Math.Max(y, row * 4); line < Math.Min(y + height, row * 4 + 4); line++)
                    block.Slice((line % 4 * 4 + left % 4) * 4, wide * 4).CopyTo(pixels[(((line - y) * width + left - x) * 4)..]);
            }
    }

    /// <summary>One number for each pixel, with masks that say which of its bits are the red, green, blue and alpha.</summary>
    private static void ReadPlain(ReadOnlySpan<byte> data, int x, int y, int width, int height, Span<byte> pixels, string name)
    {
        var (allWide, allHigh) = DdsSize(data, name);
        var body = data[128..];
        int bits = BinaryPrimitives.ReadInt32LittleEndian(data[88..]), bytes = bits / 8;
        if (bytes is < 1 or > 4 || (long)allWide * allHigh * bytes > body.Length)
            throw new GameFileException($"{name}: .dds pictures with {bits} bits a pixel are not supported or it is cut off.");
        uint red = BinaryPrimitives.ReadUInt32LittleEndian(data[92..]), green = BinaryPrimitives.ReadUInt32LittleEndian(data[96..]);
        uint blue = BinaryPrimitives.ReadUInt32LittleEndian(data[100..]);
        uint alpha = (data[80] & 1) != 0 ? BinaryPrimitives.ReadUInt32LittleEndian(data[104..]) : 0;
        for (int i = 0; i < width * height; i++)
        {
            int from = ((y + i / width) * allWide + x + i % width) * bytes;
            uint value = 0;
            for (int n = 0; n < bytes; n++)
                value |= (uint)body[from + n] << (8 * n);
            pixels[i * 4] = Part(value, blue, 0);
            pixels[i * 4 + 1] = Part(value, green, 0);
            pixels[i * 4 + 2] = Part(value, red, 0);
            pixels[i * 4 + 3] = Part(value, alpha, 255);
        }
    }

    /// <summary>The bits under the mask as a strength from 0 to 255; <paramref name="none"/> if the picture has no such bits.</summary>
    private static byte Part(uint value, uint mask, byte none)
    {
        if (mask == 0)
            return none;
        int shift = BitOperations.TrailingZeroCount(mask);
        ulong top = mask >> shift;
        return (byte)((((value & mask) >> shift) * 255ul + top / 2) / top);
    }

    /// <summary>True-colour .tga, plain or run-length packed.</summary>
    public static Picture ReadTga(ReadOnlySpan<byte> data, string name = "picture")
    {
        if (data.Length < 18 || data[1] != 0 || (data[2] != 2 && data[2] != 10) || (data[16] != 24 && data[16] != 32))
            throw new GameFileException($"{name}: this kind of .tga picture is not supported.");
        var (width, height) = Possible(BinaryPrimitives.ReadUInt16LittleEndian(data[12..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[14..]), name);
        int bytes = data[16] / 8;
        bool packed = data[2] == 10, fromTop = (data[17] & 0x20) != 0;
        int at = 18 + data[0], left = 0;
        bool repeat = false;
        // before the pixels are allocated: a damaged file of a few bytes could ask for a gigabyte. At best a packet is 128 pixels
        long least = packed ? (width * (long)height + 127) / 128 * (1 + bytes) : width * (long)height * bytes;
        if (at + least > data.Length)
            throw CutOff(name);
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            if (packed && left == 0)
            {
                if (at >= data.Length)
                    throw CutOff(name);
                repeat = (data[at] & 0x80) != 0;
                left = (data[at++] & 0x7F) + 1;
            }
            if (at + bytes > data.Length)
                throw CutOff(name);
            int to = ((fromTop ? i / width : height - 1 - i / width) * width + i % width) * 4;
            data.Slice(at, 3).CopyTo(pixels.AsSpan(to));
            pixels[to + 3] = bytes == 4 ? data[at + 3] : (byte)255;
            if (packed)
                left--;
            if (!packed || !repeat || left == 0)
                at += bytes;
        }
        return new(width, height, pixels);
    }
}
