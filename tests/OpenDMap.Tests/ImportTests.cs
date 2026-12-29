using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;
using static OpenDMap.Tests.PictureFiles;

namespace OpenDMap.Tests;

/// <summary>Reading the user's pictures, whatever kind of file they are.</summary>
public sealed class ImportTests
{
    private const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF;

    private static ImportedPicture Read(byte[] data, string name = "a.png") =>
        PictureImport.Read(data, name, Stop);
    private static string Problem(byte[] data, string name = "a.png") => Assert.Throws<GameFileException>(() => Read(data, name)).Message;

    private static void AssertNear(uint wanted, uint found, int most)
    {
        for (int shift = 0; shift < 32; shift += 8)
        {
            int difference = Math.Abs((int)(wanted >> shift & 255) - (int)(found >> shift & 255));
            Assert.True(difference <= most, $"{found:X8} is not near {wanted:X8}");
        }
    }

    /// <summary>Red and blue above, green and white below.</summary>
    private static Picture Corners(int width, int height) => Paint(width, height, (x, y) =>
        x < width / 2 ? y < height / 2 ? Red : Green : y < height / 2 ? Blue : 0xFFFFFFFF);

    [Fact]
    public void Still_pictures_of_every_kind()
    {
        var clear = Paint(20, 12, (x, y) => (uint)(x * 13) << 24 | 0x204060);
        var full = Corners(20, 12);
        foreach (var (picture, data, name, most) in ((Picture, byte[], string, int)[])
        [
            (clear, Encode(clear, SKEncodedImageFormat.Png), "a.png", 0),
            (full, Encode(full, SKEncodedImageFormat.Png), "wrong.jpg", 0),
            (full, Encode(full, SKEncodedImageFormat.Jpeg), "a.jpg", 60),
            (clear, Encode(clear, SKEncodedImageFormat.Webp), "a.webp", 1),
            (full, Bmp(full), "a.bmp", 0),
            (full, DdsWriter.Write(full), "a.dds", 4),
            (Paint(20, 12, (_, _) => Red), TinyClient.Tga(20, 12, Red), "a.TGA", 0),
        ])
        {
            var read = Read(data, name);
            var frame = Assert.Single(read.Frames);
            Assert.Equal((20, 12), (frame.Width, frame.Height));
            foreach (var (x, y) in ((int, int)[])[(0, 0), (19, 0), (4, 11), (15, 9)])
                if (At(picture, x, y) >> 24 > 0)
                    AssertNear(At(picture, x, y), At(frame, x, y), most);
                else
                    Assert.Equal(0u, At(frame, x, y) >> 24);
        }
    }

    /// <summary>What each of the eight notes means, by where the red, blue, green and white corner of the file is to be seen.</summary>
    [Theory, InlineData(1, "RBGW"), InlineData(2, "BRWG"), InlineData(3, "WGBR"), InlineData(4, "GWRB"), InlineData(5, "RGBW"),
     InlineData(6, "GRWB"), InlineData(7, "WBGR"), InlineData(8, "BWRG")]
    public void A_photo_stands_upright(byte origin, string corners)
    {
        var frame = Read(Turned(Encode(Corners(64, 32), SKEncodedImageFormat.Jpeg), origin)).Frames[0];
        Assert.Equal(origin < 5 ? (64, 32) : (32, 64), (frame.Width, frame.Height));
        int right = frame.Width - 4, bottom = frame.Height - 4;
        Assert.Equal(corners, string.Concat(Colour(3, 3), Colour(right, 3), Colour(3, bottom), Colour(right, bottom)));

        char Colour(int x, int y)
        {
            uint found = At(frame, x, y);
            return ((found >> 16 & 255) > 128, (found & 255) > 128) switch
            {
                (true, true) => 'W', (true, false) => 'R', (false, true) => 'B', _ => 'G',
            };
        }
    }

    [Fact]
    public void An_animation_gives_whole_frames_that_are_shown_equally_long()
    {
        // red everywhere; a green square that stays; a blue one that goes again; a hole for the next, which lies elsewhere
        var read = Read(Gif(8, 8,
            new(0, 0, 8, 8, (_, _) => 1, 10), new(0, 0, 2, 2, (_, _) => 2, 20), new(4, 4, 2, 2, (_, _) => 3, 10, After: 3),
            new(6, 0, 2, 2, (x, _) => x == 0 ? 0 : 3, 10, After: 2), new(0, 6, 2, 2, (_, _) => 2, 10)));
        Assert.Equal((6, 100), (read.Frames.Length, read.Time));
        Assert.Same(read.Frames[1], read.Frames[2]);
        (int X, int Y)[] places = [(3, 3), (0, 0), (4, 4), (6, 0), (7, 0), (0, 7)];
        var seen = read.Frames.Select(f =>
            string.Concat(places.Select(p => At(f, p.X, p.Y) switch { Red => 'r', Green => 'g', Blue => 'b', _ => '-' })));
        Assert.Equal(["rrrrrr", "rgrrrr", "rgrrrr", "rgbrrr", "rgrrbr", "rgr--g"], seen);
    }

    [Theory, InlineData("70 110 40", 11, 20, "0 0 0 1 1 1 1 1 1 2 2"), InlineData("100 100 100", 3, 100, "0 1 2"),
     InlineData("50 250", 6, 50, "0 1 1 1 1 1"), InlineData("0 0", 2, 100, "0 1"), InlineData("10 200", 3, 100, "0 1 1"),
     InlineData("90", 1, 90, "0"), InlineData("11", 1, 20, "0"),
     InlineData("1000 7", 11, 100, "0 0 0 0 0 0 0 0 0 0 1")]
    public void Uneven_times_are_made_even(string given, int count, int time, string which)
    {
        var (found, each) = PictureImport.EvenTimes([.. given.Split(' ').Select(int.Parse)]);
        Assert.Equal((count, time, which), (found.Length, each, string.Join(' ', found)));
    }

    [Fact]
    public void A_long_animation_keeps_its_length_with_as_many_frames_as_the_game_has()
    {
        var (which, time) = PictureImport.EvenTimes([.. Enumerable.Repeat(40, 300)]);
        Assert.Equal((16, 750), (which.Length, time));
        Assert.Equal((9, 290), (which[0], which[^1]));
        (which, _) = PictureImport.EvenTimes([.. Enumerable.Range(0, 5000).Select(i => 50 + i % 7)]);
        Assert.Equal(PictureImport.MaxFrames, which.Distinct().Count());
        (which, time) = PictureImport.EvenTimes([int.MaxValue]);
        Assert.Equal((1, int.MaxValue), (which.Length, time));
    }

    [Fact]
    public void Cut_off_files_are_refused()
    {
        var picture = Paint(64, 48, (x, y) => 0xFF000000 | (uint)(x * 4 << 16 | y * 5 << 8 | x * y % 251));
        GifFrame first = new(0, 0, 8, 8, (_, _) => 1, 10), second = new(0, 0, 8, 8, (_, _) => 2, 10);
        byte[] gif = Gif(8, 8, first);
        foreach (var (name, data) in ((string, byte[])[])
        [
            ("a.png", Encode(picture, SKEncodedImageFormat.Png)),
            ("a.jpg", Encode(picture, SKEncodedImageFormat.Jpeg)),
            ("a.webp", Encode(picture, SKEncodedImageFormat.Webp)),
            ("a.bmp", Bmp(picture)), ("a.dds", DdsWriter.Write(picture)), ("a.tga", TinyClient.Tga(64, 48, Red)), ("a.gif", gif),
        ])
        {
            Assert.NotEmpty(Read(data, name).Frames);
            foreach (double part in (double[])[0, 0.02, 0.1, 0.3, 0.6, 0.9])
            {
                var error = Record.Exception(() => Read(data[..(int)(data.Length * part)], name));
                Assert.True(error is GameFileException { Message: "This picture can't be read" }, $"{name} {part}: {error}");
            }
        }
        // between two frames nothing tells that one is missing, in the middle of one it shows
        byte[] two = Gif(8, 8, first, second);
        Assert.Single(Read(two[..(gif.Length - 1)]).Frames);
        Assert.Equal("This picture can't be read", Problem(two[..^10]));
        Assert.Equal("This picture can't be read", Problem("no picture at all"u8.ToArray()));
        Assert.Equal("This picture can't be read", Problem(new byte[4000], "a.tga"));
    }

    /// <summary>The size is looked at before any memory is taken for it.</summary>
    [Fact]
    public void Huge_ones_are_refused_from_their_first_bytes()
    {
        byte[] png = Encode(Corners(4, 4), SKEncodedImageFormat.Png), bmp = Bmp(Corners(4, 4));
        byte[] dds = DdsWriter.Write(Corners(4, 4)), tga = TinyClient.Tga(4, 4, Red);
        long before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var (width, height) in ((int, int)[])[(16385, 1), (1, 16385), (16384, 8193)])
        {
            Assert.Equal("This picture is too large", Problem(Sized(bmp, 18, 22, 4)));
            Assert.Equal("This picture is too large", Problem(Sized(dds, 16, 12, 4)));
            Assert.Equal("This picture is too large", Problem(Sized(tga, 12, 14, 2), "a.tga"));

            byte[] Sized(byte[] file, int widthAt, int heightAt, int bytes)
            {
                byte[] other = [.. file];
                BitConverter.GetBytes(width).AsSpan(0, bytes).CopyTo(other.AsSpan(widthAt));
                BitConverter.GetBytes(height).AsSpan(0, bytes).CopyTo(other.AsSpan(heightAt));
                return other;
            }
        }
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20);
        // the largest that is allowed, but nothing in it
        BitConverter.GetBytes(16384).CopyTo(dds, 16);
        BitConverter.GetBytes(8192).CopyTo(dds, 12);
        Assert.Equal("This picture can't be read", Problem(dds));
        // each frame alone would do
        byte[] gif = Gif(16000, 6000, new(0, 0, 1, 1, (_, _) => 1, 10), new(0, 0, 1, 1, (_, _) => 2, 10));
        Assert.Equal("This picture is too large", Problem(gif));
        Assert.Equal("This picture can't be read", Problem([.. png[..16], 0, 0, 0, 0, .. png[20..]]));
    }

    /// <summary>Damaged ones may be shown wrong, but never end the program with something else.</summary>
    [Fact]
    public void Damaged_files_do_no_harm()
    {
        var picture = Paint(32, 32, (x, y) => (uint)(x * 8 << 24 | y * 7 << 16 | x * y));
        var random = new Random(4);
        foreach (var (name, data) in ((string, byte[])[])
        [
            ("a.png", Encode(picture, SKEncodedImageFormat.Png)),
            ("a.jpg", Encode(Corners(32, 32), SKEncodedImageFormat.Jpeg)),
            ("a.webp", Encode(picture, SKEncodedImageFormat.Webp)),
            ("a.gif", Gif(8, 8, new(0, 0, 8, 8, (_, _) => 1, 10), new(2, 2, 3, 3, (_, _) => 2, 10, After: 3),
                new(1, 1, 3, 3, (_, _) => 0, 10, After: 2))),
            ("a.bmp", Bmp(Corners(32, 32))), ("a.dds", DdsWriter.Write(picture)), ("a.tga", TinyClient.Tga(16, 16, Red)),
        ])
            for (int i = 0; i < 300; i++)
            {
                byte[] bad = [.. data];
                for (int n = random.Next(1, 5); n > 0; n--)
                    bad[random.Next(random.Next(2) == 0 ? Math.Min(140, bad.Length) : bad.Length)] = (byte)random.Next(256);
                try
                {
                    Assert.All(Read(bad, name).Frames, f => Assert.Equal(f.Width * f.Height * 4, f.Pixels.Length));
                }
                catch (GameFileException e)
                {
                    Assert.StartsWith("This picture ", e.Message);
                }
            }
    }

    [Fact]
    public void A_tga_whose_program_left_the_alpha_empty_is_opaque()
    {
        byte[] file = TinyClient.Tga(4, 4, 0x00AA5500);
        Assert.Equal(0u, At(Read(file, "a.tga").Frames[0], 1, 1) >> 24); // it says that it has alpha
        file[17] = 0x20;
        Assert.Equal(0xFFAA5500, At(Read(file, "a.tga").Frames[0], 1, 1));
    }

    [Fact]
    public void Reading_can_be_stopped()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        byte[] gif = Gif(8, 8, new(0, 0, 8, 8, (_, _) => 1, 10), new(0, 0, 8, 8, (_, _) => 2, 10));
        Assert.Throws<OperationCanceledException>(() => PictureImport.Read(gif, "a.gif", stop.Token));
    }
}
