using OpenDMap.Client;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

internal static class Images
{
    public static readonly SKSamplingOptions Sharp = new(SKFilterMode.Nearest), Smooth = new(SKFilterMode.Linear);

    /// <summary>Creates an <see cref="SKPaint"/> replicating Conquer.exe's ARGB modulation and 2x Light overbright factor.</summary>
    public static SKPaint MakeLookPaint(Editing.LookColor look)
    {
        float boost = look.Light == 128 ? 1f : 2f * look.Light / 255f;
        float a = look.A / 255f, r = look.R / 255f * boost, g = look.G / 255f * boost, b = look.B / 255f * boost;
        var filter = SKColorFilter.CreateColorMatrix(
        [
            r, 0, 0, 0, 0,
            0, g, 0, 0, 0,
            0, 0, b, 0, 0,
            0, 0, 0, a, 0,
        ]);
        return new SKPaint { ColorFilter = filter };
    }

    public static void DisposeLookPaint(SKPaint? paint)
    {
        paint?.ColorFilter?.Dispose();
        paint?.Dispose();
    }

    public static void Draw(SKCanvas canvas, SKImage image, SKRectI to, SKPaint? paint = null) =>
        canvas.DrawImage(image, SKRect.Create(image.Width, image.Height), to,
            to.Width == image.Width && to.Height == image.Height ? Sharp : Smooth, paint);

    /// <summary>Halved as often as <paramref name="level"/> says; the colours are not multiplied by the alpha.</summary>
    public static Picture Read(GameFiles files, string path, int level = 0)
    {
        string found = files.FindPicture(path) ?? throw new GameFileException("it is not in the client");
        byte[] data = files.Read(found) ?? throw new GameFileException("it is not in the client");
        return PictureReader.IsDds(data) || found.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)
            ? PictureReader.Read(data, path, level) : PictureReader.Halved(Decode(data, path), level);
    }

    private static Picture Decode(byte[] data, string name)
    {
        try
        {
            using var codec = SKCodec.Create(new MemoryStream(data))
                ?? throw new GameFileException($"{name}: this kind of picture is not supported.");
            var (width, height) = PictureReader.Possible(codec.Info.Width, codec.Info.Height, name);
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            var result = codec.GetPixels(info, out byte[] pixels);
            return new(width, height, result is SKCodecResult.Success or SKCodecResult.IncompleteInput ? pixels
                : throw new GameFileException($"{name}: the picture could not be read."));
        }
        // Skia's own for some damaged files; on a worker they would end the program
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            throw new GameFileException($"{name}: the picture is damaged ({e.Message})");
        }
    }

    /// <summary>Works in <paramref name="pixels"/>, whose colours are multiplied by the alpha afterwards.</summary>
    public static SKImage ToImage(int width, int height, Span<byte> pixels)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        Premultiply(pixels[..info.BytesSize]);
        return SKImage.FromPixelCopy(info, pixels[..info.BytesSize]);
    }

    /// <summary>Where the picture has more than a breath of colour, in parts of its size.</summary>
    public static SKRect Visible(int width, int height, byte[] pixels)
    {
        int left = width, top = height, right = 0, bottom = 0;
        for (int y = 0, at = 3; y < height; y++)
            for (int x = 0; x < width; x++, at += 4)
                if (pixels[at] > 8)
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + 1), y + 1);
        return right == 0 ? new(0, 0, 1, 1) : new((float)left / width, (float)top / height, (float)right / width, (float)bottom / height);
    }

    private static void Premultiply(Span<byte> pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int a = pixels[i + 3];
            if (a == 255)
                continue;
            pixels[i] = (byte)((pixels[i] * a + 127) / 255);
            pixels[i + 1] = (byte)((pixels[i + 1] * a + 127) / 255);
            pixels[i + 2] = (byte)((pixels[i + 2] * a + 127) / 255);
        }
    }
}
