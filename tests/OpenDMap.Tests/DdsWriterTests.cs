using System.Buffers.Binary;
using System.Text;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>
/// What is written is read back by <see cref="PictureReader"/>; and a part of a picture is the same as that part of the whole.
/// </summary>
public class DdsWriterTests(ITestOutputHelper output)
{
    private static Picture Paint(int width, int height, Func<int, int, (int B, int G, int R, int A)> colour)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            var (b, g, r, a) = colour(i % width, i / width);
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) =
                ((byte)Math.Clamp(b, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(r, 0, 255), (byte)a);
        }
        return new(width, height, pixels);
    }

    /// <summary>Grass with stones, softly mixed with earth: grain, edges and two hues, much as in the game's ground.</summary>
    private static Picture Mixed(int width, int height, Func<int, int, int>? alpha = null)
    {
        var random = new Random(7);
        return Paint(width, height, (x, y) =>
        {
            double grass = .5 + .5 * Math.Sin((x + .6 * y) / 23), stone = Math.Sin(x / 5.0) * Math.Sin(y / 7.0) > .55 ? 1.5 : 1;
            int light = (int)(10 * Math.Sin(x * .9) * Math.Cos(y * .7)) + random.Next(-4, 5);
            int Of(int green, int earth) => (int)((green * grass + earth * (1 - grass) + light) * stone);
            return (Of(40, 60), Of(110, 90), Of(70, 130), alpha?.Invoke(x, y) ?? 255);
        });
    }

    private static (int Most, double Decibels) Off(Picture wanted, Picture got)
    {
        Assert.Equal((wanted.Width, wanted.Height, wanted.Pixels.Length), (got.Width, got.Height, got.Pixels.Length));
        long sum = 0, count = 0;
        int most = 0;
        for (int i = 0; i < wanted.Pixels.Length; i++)
        {
            if (i % 4 == 3 || wanted.Pixels[i | 3] == 0)
                continue;
            int off = Math.Abs(wanted.Pixels[i] - got.Pixels[i]);
            (most, sum, count) = (Math.Max(most, off), sum + off * off, count + 1);
        }
        return (most, 10 * Math.Log10(255.0 * 255 * count / Math.Max(1, sum)));
    }

    private static string Kind(byte[] dds) => Encoding.ASCII.GetString(dds, 84, 4);

    [Fact]
    public void One_colour_stays_nearly_the_same()
    {
        var random = new Random(3);
        int most = 0;
        for (int n = 0; n < 1256; n++)
        {
            var (b, g, r) = n < 256 ? (n, n, n) : (random.Next(256), random.Next(256), random.Next(256));
            var plain = Paint(4, 4, (_, _) => (b, g, r, 255));
            most = Math.Max(most, Off(plain, PictureReader.ReadDds(DdsWriter.Write(plain))).Most);
        }
        output.WriteLine($"at most {most} of 255 off");
        Assert.InRange(most, 0, 4);
    }

    [Fact]
    public void Ground_stays_good_and_a_second_time_changes_hardly_anything()
    {
        var mixed = Mixed(256, 256);
        byte[] dds = DdsWriter.Write(mixed);
        Assert.Equal("DXT1", Kind(dds));
        Assert.Equal(128 + 256 * 256 / 2, dds.Length);
        var once = PictureReader.ReadDds(dds);
        double first = Off(mixed, once).Decibels, second = Off(once, PictureReader.ReadDds(DdsWriter.Write(once))).Decibels;
        // slow changes with little contrast, as in snow or sky, where steps would be seen first
        var sky = Paint(128, 128, (x, y) => (200 + x / 9, 170 + y / 7, 150 + (x + y) / 13, 255));
        double smooth = Off(sky, PictureReader.ReadDds(DdsWriter.Write(sky))).Decibels;
        output.WriteLine($"{first:0.0} dB, a second time {second:0.0}, smooth {smooth:0.0}");
        Assert.True(first >= 38, $"{first}");
        Assert.True(second >= 50, $"{second}");
        Assert.True(smooth >= 44, $"{smooth}");
    }

    /// <summary>In DXT1 the fourth colour is clear if the first of the two isn't the larger one.</summary>
    [Fact]
    public void Nothing_becomes_clear_by_accident()
    {
        var random = new Random(11);
        // noise; two colours; colours so near that both ends become the same
        foreach (var picture in (Picture[])[Paint(64, 64, (_, _) => (random.Next(256), random.Next(256), random.Next(256), 255)),
            Paint(64, 64, (x, y) => (x * y % 3 == 0 ? (255, 255, 255, 255) : (0, 0, 0, 255))),
            Paint(64, 64, (x, y) => (x * 4 + random.Next(3), y * 4 + random.Next(3), 100, 255)),
            Paint(64, 64, (_, _) => (0, 0, 0, 255))])
        {
            byte[] dds = DdsWriter.Write(picture);
            Assert.Equal("DXT1", Kind(dds));
            Assert.All(PictureReader.ReadDds(dds).Pixels.Where((_, i) => i % 4 == 3), a => Assert.Equal(255, a));
            for (int at = 128; at < dds.Length; at += 8) // whatever reads it
                Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(dds.AsSpan(at)) > BinaryPrimitives.ReadUInt16LittleEndian(dds.AsSpan(at
                    + 2)) || BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(at + 4)) == 0);
        }
    }

    [Fact]
    public void A_picture_with_clear_parts_keeps_them()
    {
        var soft = Mixed(64, 64, (x, y) => Math.Clamp((x - 10) * 9, 0, 255));
        byte[] dds = DdsWriter.Write(soft);
        Assert.Equal("DXT3", Kind(dds));
        Assert.Equal(128 + 64 * 64, dds.Length);
        var again = PictureReader.ReadDds(dds);
        for (int i = 3; i < soft.Pixels.Length; i += 4)
            Assert.InRange(again.Pixels[i], soft.Pixels[i] - 8, soft.Pixels[i] + 8);
        // black below the clear pixels doesn't darken the others of a block
        var leaf = Paint(16, 16, (x, _) => x % 4 == 1 ? (0, 0, 0, 0) : (200, 220, 90 + x, 255));
        Assert.InRange(Off(leaf, PictureReader.ReadDds(DdsWriter.Write(leaf))).Most, 0, 4);
        // wholly clear, and one pixel that is nearly full: no DXT1
        var none = PictureReader.ReadDds(DdsWriter.Write(Paint(8, 8, (_, _) => (10, 20, 30, 0))));
        Assert.All(none.Pixels.Where((_, i) => i % 4 == 3), a => Assert.Equal(0, a));
        Assert.Equal("DXT3", Kind(DdsWriter.Write(Paint(8, 8, (x, y) => (10, 20, 30, x + y == 14 ? 254 : 255)))));
    }

    [Theory, InlineData(1, 1), InlineData(5, 3), InlineData(2, 9), InlineData(127, 66)]
    public void Any_size_comes_back(int width, int height)
    {
        foreach (bool clear in (bool[])[false, true])
        {
            var picture = Paint(width, height, (x, y) => (60 + x / 2, 200 - y, 90, clear && x == 0 ? 0 : 255));
            byte[] dds = DdsWriter.Write(picture);
            Assert.Equal((width, height), PictureReader.DdsSize(dds));
            Assert.Equal(128 + (width + 3) / 4 * ((height + 3) / 4) * (clear ? 16 : 8), dds.Length);
            Assert.InRange(Off(picture, PictureReader.ReadDds(dds)).Most, 0, 6);
        }
    }

    [Fact]
    public void The_start_is_the_one_of_the_games_own_files()
    {
        byte[] head = DdsWriter.Write(Mixed(12, 8))[..128], wanted = new byte[128];
        "DDS "u8.CopyTo(wanted);
        "DXT1"u8.CopyTo(wanted.AsSpan(84));
        (wanted[4], wanted[8], wanted[9], wanted[12], wanted[16], wanted[76], wanted[80], wanted[109]) = (124, 7, 0x10, 8, 12, 32, 4, 0x10);
        Assert.Equal(wanted, head);
    }

    /// <summary>Large ones are made by several threads, small ones by one.</summary>
    [Fact]
    public void A_large_picture_is_made_of_the_same_blocks()
    {
        var whole = Mixed(1024, 600);
        byte[] dds = DdsWriter.Write(whole);
        byte[] part = new byte[64 * 32 * 4];
        for (int line = 0; line < 32; line++)
            whole.Pixels.AsSpan(((500 + line) * 1024 + 640) * 4, 64 * 4).CopyTo(part.AsSpan(line * 64 * 4));
        Assert.Equal(PictureReader.ReadDds(DdsWriter.Write(new(64, 32, part))).Pixels, PictureReader.ReadDds(dds, 640, 500, 64, 32).Pixels);
    }

    /// <summary>A .dds of any kind with noise in it.</summary>
    private static byte[] Noise(string kind, int width, int height)
    {
        int bytes = kind[0] == 'D' ? 0 : int.Parse(kind) / 8;
        byte[] data =
            new byte[128 + (bytes > 0 ? width * height * bytes : (width + 3) / 4 * ((height + 3) / 4) * (kind == "DXT1" ? 8 : 16))];
        new Random(5).NextBytes(data.AsSpan(128));
        "DDS "u8.CopyTo(data);
        uint[] masks = bytes switch { 4 => [0xFF0000, 0xFF00, 0xFF, 0xFF000000], 3 => [0xFF0000, 0xFF00, 0xFF, 0],
            _ => [0xF00, 0xF0, 0xF, 0xF000] };
        foreach (var (at, value) in ((int, uint)[])[(12, (uint)height), (16, (uint)width), (80, bytes == 0 ? 4u : 0x41),
            (88, (uint)bytes * 8), .. masks.Select((m, i) => (92 + i * 4, m))])
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
        if (bytes == 0)
            Encoding.ASCII.GetBytes(kind).CopyTo(data, 84);
        return data;
    }

    [Theory, InlineData("DXT1"), InlineData("DXT3"), InlineData("DXT5"), InlineData("16"), InlineData("24"), InlineData("32")]
    public void A_part_is_the_same_as_that_part_of_the_whole(string kind)
    {
        const int Width = 23, Height = 18; // both end inside a block
        byte[] data = Noise(kind, Width, Height);
        var whole = PictureReader.ReadDds(data);
        Assert.Equal((Width, Height), (whole.Width, whole.Height));
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                foreach (int width in (int[])[1, 3, 8, Width - x])
                    foreach (int height in (int[])[1, 6, Height - y])
                    {
                        if (x + width > Width || y + height > Height)
                            continue;
                        var part = PictureReader.ReadDds(data, x, y, width, height);
                        Assert.Equal((width, height, width * height * 4), (part.Width, part.Height, part.Pixels.Length));
                        for (int line = 0; line < height; line++)
                            Assert.True(part.Pixels.AsSpan(line * width * 4, width * 4)
                                .SequenceEqual(whole.Pixels.AsSpan(((y + line) * Width + x) * 4, width * 4)),
                                $"{width} x {height} at {x}, {y}");
                    }
    }

    [Theory, InlineData("DXT1"), InlineData("DXT5"), InlineData("32")]
    public void What_is_not_a_part_is_refused(string kind)
    {
        byte[] data = Noise(kind, 23, 18);
        foreach (var (x, y, width, height) in ((int, int, int, int)[])[(-1, 0, 4, 4), (0, -1, 4, 4), (0, 0, 24, 1), (0, 0, 1, 19),
            (20, 0, 4, 1), (0, 0, 0, 4), (0, 0, 4, -4), (int.MaxValue, 0, 1, 1), (1, 1, int.MaxValue, 1)])
            Assert.Throws<ArgumentException>(() => PictureReader.ReadDds(data, x, y, width, height));
        // a cut off picture is damaged, also where the part is still there
        Assert.Contains("stone.dds",
            Assert.Throws<GameFileException>(() => PictureReader.ReadDds(data[..^1], 0, 0, 1, 1, "stone.dds")).Message);
        Assert.Throws<GameFileException>(() => PictureReader.ReadDds(data[..100], 0, 0, 1, 1));
    }
}
