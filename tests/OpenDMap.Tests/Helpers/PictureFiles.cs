using System.Buffers.Binary;
using System.Runtime.InteropServices;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>Makes the files of pictures as a user could have them.</summary>
internal static class PictureFiles
{
    /// <summary>One picture in a .gif: where it lies, and its pixels as numbers in the colour table.</summary>
    /// <param name="Time">In hundredths of a second.</param>
    /// <param name="After">1: it stays. 2: its place is cleared. 3: what was there before comes back.</param>
    public sealed record GifFrame(int X, int Y, int Width, int Height, Func<int, int, int> Pixel, int Time, int After = 1);

    public static Picture Paint(int width, int height, Func<int, int, uint> argb)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(pixels.AsSpan(i * 4), argb(i % width, i / width));
        return new(width, height, pixels);
    }

    public static uint At(Picture picture, int x, int y) =>
        BinaryPrimitives.ReadUInt32LittleEndian(picture.Pixels.AsSpan((y * picture.Width + x) * 4));

    /// <summary>How far two pictures are apart where they are seen: their colours times the alpha, and the alpha.</summary>
    public static (int Most, double Mean) Apart(Picture one, Picture other)
    {
        Assert.Equal((one.Width, one.Height), (other.Width, other.Height));
        int Seen(Picture of, int i) => i % 4 == 3 ? of.Pixels[i] : (of.Pixels[i] * of.Pixels[i | 3] + 127) / 255;
        int[] off = [.. Enumerable.Range(0, one.Pixels.Length).Select(i => Math.Abs(Seen(one, i) - Seen(other, i)))];
        return (off.Max(), off.Average());
    }

    public static byte[] Encode(Picture picture, SKEncodedImageFormat format, int quality = 100)
    {
        bool opaque = !Enumerable.Range(0, picture.Pixels.Length / 4).Any(i => picture.Pixels[i * 4 + 3] < 255);
        var alpha = opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
        using var bitmap = new SKBitmap(new SKImageInfo(picture.Width, picture.Height, SKColorType.Bgra8888, alpha));
        Marshal.Copy(picture.Pixels, 0, bitmap.GetPixels(), picture.Pixels.Length);
        using var data = bitmap.Encode(format, quality);
        return data.ToArray();
    }

    /// <summary>A .jpg with the note how the camera was held, 1 to 8.</summary>
    public static byte[] Turned(byte[] jpeg, byte origin) =>
        [.. jpeg[..2], 0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "II*\0"u8, 8, 0, 0, 0, 1, 0,
            0x12, 1, 3, 0, 1, 0, 0, 0, origin, 0, 0, 0, 0, 0, 0, 0, .. jpeg[2..]];

    /// <summary>A .bmp of 24 bits, from the bottom up.</summary>
    public static byte[] Bmp(Picture picture)
    {
        int row = (picture.Width * 3 + 3) / 4 * 4;
        var w = new ByteWriter();
        w.Bytes("BM"u8);
        int size = row * picture.Height;
        foreach (int value in (int[])[54 + size, 0, 54, 40, picture.Width, picture.Height, 1 | 24 << 16, 0, size, 0, 0, 0, 0])
            w.I32(value);
        for (int y = picture.Height - 1; y >= 0; y--)
        {
            for (int x = 0; x < picture.Width; x++)
                w.Bytes(picture.Pixels.AsSpan((y * picture.Width + x) * 4, 3));
            w.Bytes(new byte[row - picture.Width * 3]);
        }
        return w.ToArray();
    }

    /// <summary>A .gif with four colours: 0 clear, 1 red, 2 green, 3 blue.</summary>
    public static byte[] Gif(int width, int height, params GifFrame[] frames)
    {
        var w = new ByteWriter();
        w.Bytes("GIF89a"u8);
        w.U16((ushort)width);
        w.U16((ushort)height);
        w.Bytes([0xF1, 0, 0, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);
        foreach (var frame in frames)
        {
            w.Bytes([0x21, 0xF9, 4, (byte)(frame.After << 2 | 1)]);
            w.U16((ushort)frame.Time);
            w.Bytes([0, 0, 0x2C]);
            foreach (int value in (int[])[frame.X, frame.Y, frame.Width, frame.Height])
                w.U16((ushort)value);
            w.U8(0);
            Codes(w, frame);
        }
        w.U8(0x3B);
        return w.ToArray();
    }

    /// <summary>The colours as they are, three bits each. The table of the format is emptied before it would need four.</summary>
    private static void Codes(ByteWriter w, GifFrame frame)
    {
        const int empty = 4, end = 5;
        var codes = new List<int>();
        for (int i = 0; i < frame.Width * frame.Height; i++)
        {
            if (i % 2 == 0)
                codes.Add(empty);
            codes.Add(frame.Pixel(i % frame.Width, i / frame.Width));
        }
        codes.Add(end);
        byte[] data = new byte[(codes.Count * 3 + 7) / 8];
        for (int i = 0; i < codes.Count * 3; i++)
            data[i / 8] |= (byte)((codes[i / 3] >> i % 3 & 1) << i % 8);
        w.U8(2);
        foreach (byte[] part in data.Chunk(255))
        {
            w.U8((byte)part.Length);
            w.Bytes(part);
        }
        w.U8(0);
    }
}
