using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class PixelTests
{
    private static readonly byte[] Red = [0, 0, 255, 255], Green = [0, 255, 0, 255], Magenta = [255, 0, 255, 255], Clear = [0, 0, 0, 0];

    private static Picture Tga(PaintFixture fixture, string path) => PictureReader.ReadTga(fixture.Tiny.Read(path), path);
    private static byte[] Pixel(Picture picture, int x, int y) =>
        picture.Pixels.AsSpan((y % picture.Height * picture.Width + x % picture.Width) * 4, 4).ToArray();

    [Fact]
    public void Pieces_are_shown_pixel_for_pixel()
    {
        using var fixture = new PaintFixture("mud");
        var pieces = Enumerable.Range(0, 4).Select(i => Tga(fixture, $"data/map/puzzle/mud/mud{i:000}.tga")).ToArray();
        var random = new Random(1);
        for (int n = 0; n < 12; n++)
        {
            int x = random.Next(1024), y = random.Next(768), piece = y / 128 * 8 + x / 128;
            Assert.Equal(piece == 26 ? Clear : Pixel(pieces[(piece + piece / 8) % 4], x, y), fixture.At(null, x, y));
        }
        Assert.Equal(Clear, fixture.At(null, 2 * 128 + 5, 3 * 128 + 5)); // the hole
    }

    [Fact]
    public void Pieces_of_256_and_pictures_of_another_size_fit()
    {
        // drawn at 256 a picture of 64 x 64 is stretched, and one of 256 is just itself
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/test.ani", 3, 2, i => (ushort)(i % 2)), 256);
        Assert.Equal((3, 2), (fixture.None.Columns, fixture.None.Rows));
        Assert.Equal((Red, Green, Red), (fixture.At(null, 255, 0), fixture.At(null, 256, 0), fixture.At(null, 256, 300)), Same);
        using var small = new PaintFixture("mud", TinyClient.Ground("ani/test.ani", 3, 2, i => (ushort)(i % 2)), 128);
        Assert.Equal((2, 1), (small.None.Columns, small.None.Rows)); // the last tile hangs over
        Assert.Equal((Red, Green, Clear), (small.At(null, 127, 0), small.At(null, 128, 0), small.At(null, 400, 0)), Same);

        static bool Same((byte[], byte[], byte[]) a, (byte[], byte[], byte[]) b) =>
            a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3);
    }

    /// <summary>Against the rule written out: the parts one over another, each by its share.</summary>
    [Fact]
    public void Blocks_mix_their_textures_by_corners()
    {
        using var fixture = new PaintFixture("blend");
        var file = (PaintedGround)fixture.Ground.File;
        Picture[] textures = [Tga(fixture, "data/map/puzzle/grass/grass000.tga"), Tga(fixture, "data/map/puzzle/earth/earth000.tga"),
            Tga(fixture, "data/map/puzzle/road/road000.tga")];
        var random = new Random(2);
        int mixed = 0;
        for (int block = 0; block < 9; block++)
        {
            byte[] tile = fixture.Tile(null, block % 3, block / 3);
            var parts = file.Blocks[block];
            for (int n = 0; n < 500; n++)
            {
                int x = random.Next(256), y = random.Next(256);
                double[] want = new double[3];
                for (int i = 0; i < parts.Length; i++)
                {
                    float share = CornerPaint.Share(i == 0 ? CornerPaint.FirstBits(parts) : parts[i].Corners,
                        (x + 0.5f) / 64, (y + 0.5f) / 64);
                    mixed += share is > 0 and < 1 ? 1 : 0;
                    for (int k = 0; k < 3; k++)
                        want[k] += (Pixel(textures[parts[i].Texture], x, y)[k] - want[k]) * share;
                }
                for (int k = 0; k < 3; k++)
                    Assert.Equal(want[k], tile[(y * 256 + x) * 4 + k], 0.6);
                Assert.Equal(255, tile[(y * 256 + x) * 4 + 3]);
            }
        }
        Assert.True(mixed > 200);
    }

    private static GroundPaint Whole(PaintFixture fixture, PaintSource source)
    {
        byte[] full = new byte[PaintPlane.Count];
        full.AsSpan().Fill(255);
        var paint = fixture.With(source);
        return paint.WithTiles([.. Enumerable.Range(0, paint.Columns * paint.Rows)
            .Select(i => (i % paint.Columns, i / paint.Columns, TileEdits.Put(null, 0, full)))]);
    }

    [Fact]
    public void A_texture_repeats_from_the_top_left_and_a_family_changes_with_each_repeat()
    {
        using var fixture = new PaintFixture("mud");
        var road = Tga(fixture, "data/map/puzzle/road/road000.tga");
        Assert.Equal(Pixel(road, 700, 530), fixture.At(Whole(fixture, PaintFixture.Road), 700, 530));

        string[] paths = [.. Enumerable.Range(0, 4).Select(i => $"data/map/puzzle/mud/mud{i:000}.tga")];
        var members = paths.Select(p => Tga(fixture, p)).ToArray();
        var family = Whole(fixture, new(PaintKind.Texture, [.. paths]));
        var seen = new HashSet<int>();
        for (int row = 0; row < 6; row++)
            for (int column = 0; column < 8; column++)
            {
                byte[] tile = fixture.Tile(family, column / 2, row / 2);
                int which = Array.FindIndex(members, m => Enumerable.Range(0, 128)
                    .All(i => Pixel(m, i, i).AsSpan()
                    .SequenceEqual(tile.AsSpan(((row % 2 * 128 + i) * 256 + column % 2 * 128 + i) * 4, 4))));
                Assert.InRange(which, 0, 3);
                seen.Add(which);
            }
        Assert.Equal(4, seen.Count);
        fixture.AssertLooksSame(family, family with { }); // always the same choice
    }

    [Fact]
    public void Shares_mix_the_colours()
    {
        using var fixture = new PaintFixture("mud");
        var paint = fixture.With(new(PaintKind.Texture, ["data/red.tga"]), new(PaintKind.Texture, ["data/green.tga"]), PaintSource.Hole);
        byte[] Flat(int value) => [.. Enumerable.Repeat((byte)value, PaintPlane.Count)];
        var tile = TileEdits.Put(TileEdits.Put(null, 0, Flat(255)), 1, Flat(51));
        Assert.Equal([0, 51, 204, 255], fixture.At(paint.WithTiles([(1, 1, tile)]), 300, 300));
        // a hole takes from the alpha, not from the colour
        Assert.Equal([0, 51, 204, 204], fixture.At(paint.WithTiles([(1, 1, TileEdits.Put(tile, 2, Flat(51)))]), 300, 300));
        Assert.Equal(Clear, fixture.At(paint.WithTiles([(1, 1, TileEdits.Put(null, 2, Flat(255)))]), 300, 300));
    }

    [Fact]
    public void A_picture_is_stretched_over_its_rectangle_and_gives_its_alpha()
    {
        using var fixture = new PaintFixture("mud");
        fixture.Tiny.Write("data/wide.tga", TinyClient.Tga(100, 50, 0xFFFF0000, clear: 10));
        var picture = new PaintSource(PaintKind.Picture, ["data/wide.tga"], 200, 100, 400, 200);
        byte[] alpha = new byte[600 * 400];
        fixture.Pixels.Alpha(picture, 100, 50, 600, 400, alpha);
        int At(int x, int y) => alpha[(y - 50) * 600 + x - 100];
        Assert.Equal((0, 0, 255, 0, 0), (At(190, 200), At(220, 200), At(400, 200), At(400, 110), At(650, 200)));
        Assert.InRange(At(239, 200), 90, 165); // evenly from the last clear pixel to the first full one

        // the colour doesn't get darker where it goes over into clear
        var paint = PaintEdits.WholeGround(fixture.None, picture, fixture.Pixels, null, Stop);
        Assert.Equal(Red, fixture.At(paint, 400, 200));
        var rim = fixture.At(paint, 239, 200);
        Assert.Equal((0, 0, 255), (rim[0], rim[1], rim[2]));
        Assert.InRange(rim[3], 90, 165);
        Assert.Equal(fixture.At(null, 700, 200), fixture.At(paint, 700, 200)); // nothing beside it
    }

    [Fact]
    public void Another_ground_is_seen_where_it_lies()
    {
        using var fixture = new PaintFixture("mud");
        using var blend = new PaintFixture("blend");
        var paint = Whole(fixture, new(PaintKind.Ground, ["map\\puzzlesave\\blend.pux"], 100, -30, 256));
        Assert.Equal(blend.At(null, 400, 370), fixture.At(paint, 300, 400));
        Assert.Equal((0, 0), (fixture.At(paint, 300, 20)[3], fixture.At(paint, 700, 400)[3])); // beside it is nothing
        // the map's own is the original without any paint
        fixture.AssertLooksSame(null, Whole(fixture, PaintEdits.OwnGround(fixture.Ground.Stamp)));
    }

    [Fact]
    public void What_is_not_there_is_magenta()
    {
        using var fixture = new PaintFixture("mud");
        PaintSource gone = new(PaintKind.Texture, ["data/map/puzzle/grass/gone.tga"]),
            ground = new(PaintKind.Ground, ["map/puzzle/gone.pul"], Width: 128), bad = new(PaintKind.Texture, ["data/bad.tga"]);
        fixture.Tiny.Write("data/bad.tga", [1, 2, 3]);
        foreach (var source in new[] { gone, ground, bad, new(PaintKind.Picture, ["data/bad.tga"], 0, 0, 1024, 768) })
        {
            Assert.True(fixture.Pixels.Missing(source));
            Assert.Equal(Magenta, fixture.At(Whole(fixture, source), 300, 300));
        }
        Assert.False(fixture.Pixels.Missing(PaintFixture.Road) || fixture.Pixels.Missing(PaintSource.Hole)
            || fixture.Pixels.Missing(new(PaintKind.Ground, ["map/puzzlesave/blend.pux"], Width: 256)));
        // what wasn't there is found when it comes, without a new cache
        fixture.Files.Add(new Dictionary<string, byte[]> { ["map/puzzle/gone.pul"] = TinyClient.Ground("ani/test.ani", 8, 6, _ => 0) });
        Assert.Equal(Red, fixture.At(Whole(fixture, ground), 300, 300));

        // in the original a missing piece shows the background, as in the game
        using var holes = new PaintFixture("mud", TinyClient.Ground("ani/test.ani", 4, 2, _ => 77));
        Assert.Equal(Clear, holes.At(null, 100, 100));
    }

    [Fact]
    public void Paint_of_a_ground_of_another_size_is_not_shown()
    {
        using var fixture = new PaintFixture("mud");
        var paint = Whole(fixture, PaintFixture.Road);
        fixture.AssertLooksSame(null, paint with { Under = paint.Under with { Columns = 7 } });
        fixture.AssertLooksSame(paint, paint with { Under = paint.Under with { Hash = "0000000000000000" } });
    }

    [Fact]
    public void The_pipette_names_what_shows()
    {
        using var fixture = new PaintFixture("blend");
        Assert.Equal(PaintFixture.Earth, fixture.Pixels.At(null, 384, 384));
        Assert.Equal(PaintFixture.Grass, fixture.Pixels.At(null, 700, 700));
        var paint = new PaintStroke(fixture.With(PaintFixture.Road, PaintSource.Hole), fixture.Pixels, 0, 200, 50, 100,
            true).To(700, 700);
        paint = new PaintStroke(paint, fixture.Pixels, 1, 200, 50, 100, false).To(384, 384);
        Assert.Equal(PaintFixture.Road, fixture.Pixels.At(paint, 700, 700));
        Assert.Equal(PaintSource.Hole, fixture.Pixels.At(paint, 384, 384));
        // the original that was brought back over a road on corners is what it was
        var back = new PaintStroke(paint, fixture.Pixels, -1, 60, 0, 100, false).To(700, 700);
        Assert.Equal((PaintFixture.Road, PaintFixture.Grass), (fixture.Pixels.At(back, 640, 700), fixture.Pixels.At(back, 700, 700)));
        Assert.Null(fixture.Pixels.At(paint, 768, 10));
        Assert.Null(fixture.Pixels.At(paint, double.NaN, 10));
        using var mud = new PaintFixture("mud");
        Assert.Null(mud.Pixels.At(null, 100, 100));
    }

    [Fact]
    public void The_cache_keeps_what_was_used_last_within_its_budget()
    {
        using var fixture = new PaintFixture("mud");
        var cache = new PixelCache(fixture.Files, 600_000); // two pictures of 256 x 256
        var red = cache.Get("data/red.tga");
        var green = cache.Get("data/green.tga");
        Assert.Same(red, cache.Get("DATA\\red.tga"));
        cache.Get("data/map/puzzle/road/road000.tga");
        Assert.Same(red, cache.Get("data/red.tga"));
        Assert.NotSame(green, cache.Get("data/green.tga"));
        Assert.Null(cache.Get("data/nowhere.tga"));
    }

    /// <summary>
    /// Of a large picture only a part is read.
    /// </summary>
    [Fact]
    public void A_large_dds_is_read_in_parts()
    {
        using var fixture = new PaintFixture("mud");
        // 2048 x 1024 in DXT1, every block another one
        const int width = 2048, height = 1024;
        var w = new ByteWriter();
        w.Bytes("DDS "u8);
        foreach (int value in (int[])[124, 0x81007, height, width, width * height / 2, 0, 0, .. new int[11], 32, 4, 0x31545844, 0, 0, 0, 0,
            0, 0x1000, 0, 0, 0, 0])
            w.I32(value);
        byte[] blocks = new byte[width * height / 2];
        new Random(9).NextBytes(blocks);
        for (int i = 0; i < blocks.Length; i += 8) // the first colour above the second: no clear pixels
            (blocks[i + 1], blocks[i + 3]) = ((byte)(blocks[i + 1] | 0x80), (byte)(blocks[i + 3] & 0x7F));
        w.Bytes(blocks);
        byte[] dds = w.ToArray();
        fixture.Tiny.Write("data/large.dds", dds);
        var whole = PictureReader.ReadDds(dds);
        // a quarter of it, small enough to be read whole
        byte[] quarter = [.. Enumerable.Range(0, height).SelectMany(y => whole.Pixels.AsSpan((y * width + 512) * 4, 512 * 4).ToArray())];
        var tga = new ByteWriter();
        tga.Bytes([0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        tga.U16(512);
        tga.U16(height);
        tga.Bytes([32, 0x28]);
        tga.Bytes(quarter);
        fixture.Tiny.Write("data/quarter.tga", tga.ToArray());

        // one to one, so each pixel is known
        Assert.False(fixture.Pixels.Missing(new(PaintKind.Picture, ["data/large.dds"], 0, 0, 9, 9)));
        var paint = Whole(fixture, new(PaintKind.Picture, ["data/large.dds"], -301, -103, width, height));
        foreach (var (x, y) in new[] { (0, 0), (255, 255), (513, 300), (1023, 767) })
            Assert.Equal(Pixel(whole, x + 301, y + 103)[..3], fixture.At(paint, x, y)[..3]);

        // stretched: as the same pixels in the small one
        byte[] part = fixture.Tile(Whole(fixture, new(PaintKind.Picture, ["data/large.dds"], -1000, 0, 3000, 1500)), 0, 1);
        byte[] same = fixture.Tile(Whole(fixture, new(PaintKind.Picture, ["data/quarter.tga"], -250, 0, 750, 1500)), 0, 1);
        Assert.InRange(part.Zip(same, (a, b) => Math.Abs(a - b)).Max(), 0, 1);
    }

    /// <summary>What is drawn from far away is mixed from small pictures; nobody should see it.</summary>
    [Theory, InlineData("mud"), InlineData("blend")]
    public void A_small_tile_looks_like_the_large_one(string map)
    {
        using var fixture = new PaintFixture(map);
        fixture.Tiny.Write("data/wide.tga", TinyClient.Tga(100, 50, 0xFFFF0000, clear: 10));
        string other = map == "mud" ? "map/puzzlesave/blend.pux" : "map/puzzle/mud.pul";
        var paint = fixture.With(PaintFixture.Road, PaintSource.Hole, new(PaintKind.Picture, ["data/wide.tga"], 40, 32, 600, 400),
            new(PaintKind.Ground, [other], 64, 128, 128, 128), new(PaintKind.Texture, ["data/gone.tga"]));
        byte[] Wave(int across, int down) => [.. Enumerable.Range(0, PaintPlane.Count)
            .Select(i => (byte)(127.5 + 127.5 * Math.Sin((across * (i % 256) + down * (i / 256)) / 300.0)))];
        (int, int, PaintTile?) Over(int source, int column, int row, byte[] cover)
        {
            fixture.Pixels.Limit(paint.Sources[source], column, row, cover);
            return (column, row, TileEdits.Put(TileEdits.Put(null, source, cover), 0, Wave(-3, 9)));
        }
        byte[] Full() => [.. Enumerable.Repeat((byte)255, PaintPlane.Count)];
        paint = paint.WithTiles([Over(1, 0, 0, Wave(7, 5)), Over(2, 1, 0, Wave(7, 5)), Over(3, 0, 1, Wave(7, 5)),
            Over(4, 1, 1, Wave(7, 5)), Over(2, 2, 0, Full()), (2, 1, new([new(3, PaintPlane.Full)]))]);
        if (map == "blend")
            paint = CornerPaint.Set(paint, [6 * 13 + 6, 7 * 13 + 6, 10 * 13 + 10], GroundPaint.FirstSource);
        for (int i = 0; i < paint.Columns * paint.Rows; i++)
        {
            var (column, row) = (i % paint.Columns, i / paint.Columns);
            var large = new Picture(256, 256, fixture.Tile(paint, column, row));
            for (int halves = 1; halves <= 6; halves++)
            {
                byte[] pixels = new byte[PaintPlane.Count * 4 >> 2 * halves];
                fixture.Pixels.Tile(paint, column, row, pixels, halves);
                var (most, mean) = PictureFiles.Apart(PictureReader.Halved(large, halves), new(256 >> halves, 256 >> halves, pixels));
                Assert.True(most <= 24 && mean < 1.5, $"tile {column}, {row} of 1/{1 << halves}: {most} at most, {mean:0.00}");
            }
        }
    }

    /// <summary>Of 2, 4, 8 or 16 pictures it once made a chessboard.</summary>
    [Theory, InlineData(2), InlineData(3), InlineData(4), InlineData(8), InlineData(16)]
    public void A_family_shows_no_order(int count)
    {
        int Which(int x, int y) => (int)(GroundPixels.Hash(x, y) % count);
        const int Side = 64;
        var all = Enumerable.Range(0, Side * Side).Select(i => (X: i % Side, Y: i / Side)).ToArray();
        Assert.All(all.CountBy(p => Which(p.X, p.Y)), g => Assert.InRange(g.Value * count, Side * Side * 0.7, Side * Side * 1.3));
        for (int y = 0; y <= 16; y++)
            for (int x = y == 0 ? 1 : -16; x <= 16; x++)
                // as chance has it
                Assert.InRange(all.Count(p => Which(p.X + 20, p.Y) == Which(p.X + 20 + x, p.Y + y)) * count, Side * Side * 0.7,
                    Side * Side * 1.3);
    }

    [Fact]
    public void A_large_dds_that_is_cut_off_is_missing()
    {
        using var fixture = new PaintFixture("mud");
        byte[] dds = DdsWriter.Write(new(1200, 1200, [.. Enumerable.Repeat((byte)255, 1200 * 1200 * 4)]));
        fixture.Files.Add(new Dictionary<string, byte[]> { ["data/whole.dds"] = dds, ["data/cut.dds"] = dds[..400_000] });
        PaintSource Of(string path) => new(PaintKind.Picture, [path], 0, 0, 1024, 768);
        Assert.Equal((false, true), (fixture.Pixels.Missing(Of("data/whole.dds")), fixture.Pixels.Missing(Of("data/cut.dds"))));
        Assert.Equal(Magenta, fixture.At(Whole(fixture, Of("data/cut.dds")), 300, 300));
    }
}
