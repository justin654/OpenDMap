using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>Pictures that are broken or held by another program, read on workers as the window does.</summary>
public sealed class PictureStoreTests : LiveMap
{
    /// <summary>A .png whose head claims any size, with hardly anything behind it.</summary>
    private static byte[] Png(int width, int height)
    {
        using var small = new SKBitmap(4, 4);
        byte[] png = small.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        uint crc = ~0u;
        foreach (byte b in png.AsSpan(12, 17))
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), ~crc);
        return png;
    }

    /// <summary>An exception on a worker would end the program, and with it the work since the last autosave.</summary>
    [Theory, InlineData(30000, 30000), InlineData(23200, 23200), InlineData(1000000, 1000)]
    public void A_picture_of_an_impossible_size_is_only_a_broken_one(int width, int height)
    {
        tiny.Write("data/red.png", Png(4, 4));
        tiny.Write("data/huge.png", Png(width, height));
        client.Refresh();
        using var pictures = new PictureStore(client);
        pictures.Get("data/red.png", 0);
        pictures.Get("data/huge.png", 0);
        BlockUntil(() => !pictures.Busy);
        Assert.NotNull(pictures.Get("data/red.png", 0));
        Assert.Null(pictures.Get("data/huge.png", 0));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_picture_that_was_in_use_comes_back(bool wait)
    {
        var files = new FailingFiles(client) { Fail = path => path.EndsWith("tree.tga") ? new IOException("in use") : null };
        using var pictures = new PictureStore(files) { Wait = wait, Pause = 0 };
        SKImage? Get()
        {
            pictures.Get("data/tree.tga", 0);
            BlockUntil(() => !pictures.Busy);
            return pictures.Get("data/tree.tga", 0);
        }
        Assert.Null(Get());
        BlockUntil(() => !pictures.Busy);
        files.Fail = _ => null;
        Assert.NotNull(Get());
    }

    [Fact]
    public void One_that_waits_gives_the_size_that_was_asked_for()
    {
        using var pictures = new PictureStore(client) { Wait = true };
        Assert.Equal(32, pictures.Get("data/tree.tga", 1)!.Width);
        Assert.Equal(64, pictures.Get("data/tree.tga", 0)!.Width);
        Assert.Equal(16, pictures.Get("data/tree.tga", 2)!.Width);
    }

    [Fact]
    public void A_broken_picture_and_one_in_use_are_not_read_again_and_again()
    {
        tiny.Write("data/bush.tga", new byte[5]);
        client.Refresh();
        var files = new FailingFiles(client) { Fail = path => path.EndsWith("tree.tga") ? new IOException("in use") : null };
        using var pictures = new PictureStore(files) { Wait = true, Pause = 60_000 };
        for (int i = 0; i < 50; i++)
        {
            pictures.Get("data/tree.tga", 0);
            pictures.Get("data/bush.tga", 0);
        }
        Assert.Equal(2, files.Reads);
    }
}
