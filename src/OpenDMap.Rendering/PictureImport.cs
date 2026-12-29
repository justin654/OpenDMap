using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>
/// Whole frames, each shown for <paramref name="Time"/> milliseconds. The same one may come several times; a still picture has one.
/// </summary>
public sealed record ImportedPicture(ImmutableArray<Picture> Frames, int Time);

/// <summary>Slow; for a background thread.</summary>
public static class PictureImport
{
    /// <summary>As many as any animated picture of the clients has.</summary>
    public const int MaxFrames = 16;
    public const int MinTime = 20;
    /// <summary>For all frames together.</summary>
    public const long MaxPixels = 128L << 20;
    private const int MaxSide = 16384;

    public static GameFileException TooLarge => new("This picture is too large");
    private static GameFileException Unreadable => new("This picture can't be read");

    /// <summary>PNG, JPEG, GIF, BMP, WebP, .dds and .tga. Throws <see cref="GameFileException"/> with words for the user.</summary>
    /// <param name="name">Its ending tells a .tga; all others are known by their content.</param>
    public static ImportedPicture Read(byte[] data, string name, CancellationToken stop)
    {
        try
        {
            return PictureReader.IsDds(data) ? Still(ReadDds(data))
                : name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) ? Still(ReadTga(data)) : Decode(data, stop);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) // Skia's own for some damaged files
        {
            throw Unreadable;
        }
    }

    private static ImportedPicture Still(Picture picture) => new([picture], 100);

    private static void CheckSize(uint width, uint height)
    {
        if (width is 0 || height is 0)
            throw Unreadable;
        if (width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
            throw TooLarge;
    }

    private static Picture ReadDds(byte[] data)
    {
        if (data.Length < 128)
            throw Unreadable;
        CheckSize(BitConverter.ToUInt32(data, 16), BitConverter.ToUInt32(data, 12));
        return Known(() => PictureReader.ReadDds(data));
    }

    private static Picture ReadTga(byte[] data)
    {
        if (data.Length < 18)
            throw Unreadable;
        CheckSize(BitConverter.ToUInt16(data, 12), BitConverter.ToUInt16(data, 14));
        var picture = Known(() => PictureReader.ReadTga(data));
        // 32 bits without alpha: many programs leave zeros there
        var pixels = MemoryMarshal.Cast<byte, uint>(picture.Pixels.AsSpan());
        if ((data[17] & 15) == 0 && !pixels.ContainsAnyInRange(1u << 24, uint.MaxValue))
            foreach (ref uint pixel in pixels)
                pixel |= 0xFF000000;
        return picture;
    }

    private static Picture Known(Func<Picture> read)
    {
        try
        {
            return read();
        }
        catch (GameFileException)
        {
            throw Unreadable;
        }
    }

    private static ImportedPicture Decode(byte[] data, CancellationToken stop)
    {
        using var file = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(file) ?? throw Unreadable;
        CheckSize((uint)codec.Info.Width, (uint)codec.Info.Height);
        var frames = codec.FrameInfo;
        // a cut-off animation still gives the frames before the cut
        if (frames.Any(f => !f.FullyRecieved) || data.AsSpan().StartsWith("RIFF"u8) && BitConverter.ToUInt32(data, 4) + 8L > data.Length)
            throw Unreadable;
        if (frames.Length < 2)
            return Still(Upright(ReadFrame(codec, null, SKCodecOptions.Default), codec.EncodedOrigin));

        var (which, time) = EvenTimes([.. frames.Select(f => f.Duration)]);
        if ((long)codec.Info.Width * codec.Info.Height * which.Distinct().Count() > MaxPixels)
            throw TooLarge;
        var read = new Dictionary<int, Picture>();
        (int Number, Picture Picture)? last = null; // the newest one that stays when the next is drawn over it
        for (int i = 0; i <= which[^1]; i++)
        {
            stop.ThrowIfCancellationRequested();
            var under = frames[i].RequiredFrame < 0 ? null : last;
            var picture = ReadFrame(codec, under?.Picture, new(i, under?.Number ?? -1));
            if (frames[i].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious)
                last = (i, picture);
            if (which.Contains(i))
                read[i] = Upright(picture, codec.EncodedOrigin);
        }
        return new([.. which.Select(i => read[i])], time);
    }

    private static Picture ReadFrame(SKCodec codec, Picture? under, SKCodecOptions options)
    {
        using var colours = SKColorSpace.CreateSrgb(); // cameras and phones have others
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul, colours);
        byte[] pixels = under is null ? new byte[info.BytesSize] : [.. under.Pixels];
        var held = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            if (codec.GetPixels(info, held.AddrOfPinnedObject(), options) != SKCodecResult.Success)
                throw Unreadable;
            return new(info.Width, info.Height, pixels);
        }
        finally
        {
            held.Free();
        }
    }

    /// <summary>A camera that was held another way only notes it in the file.</summary>
    private static Picture Upright(Picture picture, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
            return picture;
        bool turned = origin >= SKEncodedOrigin.LeftTop;
        bool fromRight = origin is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomRight
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        bool fromBottom = origin is SKEncodedOrigin.BottomRight or SKEncodedOrigin.BottomLeft
            or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom;
        var (width, height) = turned ? (picture.Height, picture.Width) : (picture.Width, picture.Height);
        byte[] pixels = new byte[picture.Pixels.Length];
        Span<int> from = MemoryMarshal.Cast<byte, int>(picture.Pixels.AsSpan()), to = MemoryMarshal.Cast<byte, int>(pixels.AsSpan());
        for (int y = 0, at = 0; y < height; y++)
            for (int x = 0; x < width; x++, at++)
            {
                var (column, row) = turned ? (y, x) : (x, y);
                row = fromBottom ? picture.Height - 1 - row : row;
                column = fromRight ? picture.Width - 1 - column : column;
                to[at] = from[row * picture.Width + column];
            }
        return new(width, height, pixels);
    }

    /// <summary>
    /// The game shows all frames equally long. This says which ones to show, some of them several times, to come as close to the given
    /// times (in milliseconds) as <see cref="MaxFrames"/> allows.
    /// </summary>
    public static (ImmutableArray<int> Which, int Time) EvenTimes(IReadOnlyList<int> times)
    {
        long[] shown = [.. times.Select(t => t <= 10 ? 100L : t)]; // as browsers do; files with 0 are common
        long total = shown.Sum(), step = shown.Aggregate((a, b) => (long)BigInteger.GreatestCommonDivisor(a, b));
        int count = (int)Math.Clamp(Math.Min(total / step, total / MinTime), 1, MaxFrames);
        var which = ImmutableArray.CreateBuilder<int>(count);
        long end = shown[0];
        for (int i = 0, at = 0; i < count; i++)
        {
            while ((2 * i + 1) * total >= 2 * count * end) // the one seen at the middle of this part
                end += shown[++at];
            which.Add(at);
        }
        return (which.MoveToImmutable(), (int)Math.Clamp((total + count / 2) / count, MinTime, int.MaxValue));
    }
}
