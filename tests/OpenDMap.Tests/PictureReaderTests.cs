using System.Text;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>DDS and TGA pictures.</summary>
public sealed class PictureReaderTests
{
    private static byte[] Dds(string kind, params byte[] block) => Dds(kind, 4, 4, block);

    private static byte[] Dds(string kind, byte width, byte height, byte[] block)
    {
        byte[] data = new byte[128 + block.Length];
        "DDS "u8.CopyTo(data);
        (data[12], data[16]) = (height, width);
        data[80] = 4;
        Encoding.ASCII.GetBytes(kind).CopyTo(data, 84);
        block.CopyTo(data, 128);
        return data;
    }

    [Fact]
    public void Packed_pictures_decode()
    {
        // red and blue ends; the first pixels pick 0, 1, 2, 3
        byte[] colour = [0x00, 0xF8, 0x1F, 0x00, 0b11100100, 0, 0, 0];
        var one = PictureReader.ReadDds(Dds("DXT1", colour)).Pixels;
        Assert.Equal<byte>([0, 0, 255, 255, 255, 0, 0, 255, 85, 0, 170, 255, 170, 0, 85, 255], one[..16]);
        var three = PictureReader.ReadDds(Dds("DXT3", [0xF0, 0x08, 0, 0, 0, 0, 0, 0, .. colour])).Pixels;
        Assert.Equal<byte>([0, 255, 136, 0], [three[3], three[7], three[11], three[15]]);
        // the ends the other way round: the fourth colour is see-through
        var clear = PictureReader.ReadDds(Dds("DXT1", [0x1F, 0x00, 0x00, 0xF8, 0b11, 0, 0, 0])).Pixels;
        Assert.Equal(0, clear[3]);
        Assert.Throws<GameFileException>(() => PictureReader.ReadDds(Dds("DXT1", colour)[..130]));
    }

    /// <summary>Blocks of chance have all there is: three or four colours, both kinds of alpha, clear pixels.</summary>
    [Theory, InlineData("DXT1", 64, 64), InlineData("DXT1", 70, 41), InlineData("DXT3", 64, 48), InlineData("DXT5", 64, 48),
        InlineData("DXT5", 3, 9)]
    public void A_packed_picture_in_small_is_the_mean_of_its_pixels(string kind, byte width, byte height)
    {
        byte[] blocks = new byte[(width + 3) / 4 * ((height + 3) / 4) * (kind == "DXT1" ? 8 : 16)];
        new Random(3).NextBytes(blocks);
        byte[] data = Dds(kind, width, height, blocks);
        var whole = PictureReader.ReadDds(data);
        Assert.Equal(whole.Pixels, PictureReader.Read(data, "a.dds").Pixels);
        for (int halves = 1; halves <= 4; halves++)
            Assert.InRange(PictureFiles.Apart(PictureReader.Halved(whole, halves), PictureReader.Read(data, "a.dds", halves)).Most, 0, 2);
        Assert.Throws<GameFileException>(() => PictureReader.Read(data[..^1], "a.dds", 2));
        Assert.Throws<GameFileException>(() => PictureReader.Read(Dds("DX10", 64, 64, blocks), "a.dds", 2));
    }

    [Fact]
    public void Clear_pixels_give_no_colour_to_a_smaller_picture()
    {
        var picture = PictureFiles.Paint(4, 2, (x, _) => x < 2 ? 0xFF204060 : x == 2 ? 0x80FF0000 : 0x0000FF00);
        var half = PictureReader.Halved(picture, 1);
        Assert.Equal((2, 1, 0xFF204060u, 0x40FF0000u), (half.Width, half.Height, PictureFiles.At(half, 0, 0), PictureFiles.At(half, 1, 0)));
        Assert.Equal((1, 1), PictureReader.Halved(picture, 6) is var one ? (one.Width, one.Height) : default);
    }

    [Fact]
    public void Run_length_tga_decodes_from_the_bottom()
    {
        byte[] data = [0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0, 24, 0, 0x81, 1, 2, 3, 0x01, 4, 5, 6, 7, 8, 9];
        Assert.Equal<byte>([4, 5, 6, 255, 7, 8, 9, 255, 1, 2, 3, 255, 1, 2, 3, 255], PictureReader.ReadTga(data).Pixels);
        data.AsSpan(12, 4).Fill(0xFF); // 65535 x 65535: more than an array can hold
        Assert.Throws<GameFileException>(() => PictureReader.ReadTga(data));
        data.AsSpan(12, 4).Clear();
        Assert.Throws<GameFileException>(() => PictureReader.ReadTga(data));
    }

    /// <summary>18 bytes that say 16384 x 16384 would take a gigabyte before the first pixel is missed.</summary>
    [Theory, InlineData(2), InlineData(10)]
    public void A_tga_that_is_too_short_takes_no_memory(byte kind)
    {
        byte[] data = [0, 0, kind, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x40, 0, 0x40, 32, 0, .. new byte[100]];
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<GameFileException>(() => PictureReader.ReadTga(data));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
    }
}
