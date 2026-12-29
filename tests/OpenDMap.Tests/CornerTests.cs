using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class CornerTests
{
    /// <summary>How much of each texture is seen at a place of a block, by the rules of the game; the last: of nothing.</summary>
    private static float[] Seen(PaintedPart[] parts, float u, float v)
    {
        float[] seen = new float[9];
        seen[8] = 1;
        for (int i = 0; i < parts.Length; i++)
        {
            float share = CornerPaint.Share(i == 0 ? CornerPaint.FirstBits(parts) : parts[i].Corners, u, v);
            for (int k = 0; k < seen.Length; k++)
                seen[k] *= 1 - share;
            seen[parts[i].Texture] += share;
        }
        return seen;
    }

    private static int Top(PaintedPart[] parts, int corner) =>
        parts.LastOrDefault(p => (p.Corners >> corner & 1) != 0, new(ushort.MaxValue, 0)) is { Corners: not 0 } part ? part.Texture : -1;

    /// <summary>
    /// Holes leave a small step at some rims: the game shows the first part of a block wherever any is, and that can be another one
    /// in the next block. Nothing that is written can change that.
    /// </summary>
    [Theory]
    [InlineData(false, 0.001f)]
    [InlineData(true, 0.26f)]
    public void Random_strokes_show_what_was_painted_and_go_back_to_the_very_same_blocks(bool holes, float step)
    {
        using var fixture = new PaintFixture("blend");
        var file = (PaintedGround)fixture.Ground.File;
        var random = new Random(11);
        var paint = fixture.With(PaintFixture.Grass, PaintFixture.Earth, PaintFixture.Road, PaintSource.Hole);
        for (int stroke = 0; stroke < 200; stroke++)
        {
            var brush = new PaintStroke(paint, fixture.Pixels, random.Next(-1, holes ? 4 : 3),
                random.Next(20, 300), 50, 100, true);
            brush.To(random.Next(768), random.Next(768));
            paint = brush.To(random.Next(768), random.Next(768));
            var made = Enumerable.Range(0, 9)
                .Select(i => CornerPaint.Block(file.Blocks[i], paint, i % 3, i / 3, s => (ushort)(3 + s))).ToArray();
            for (int block = 0; block < 9; block++)
            {
                for (int i = 0; i < 25; i++)
                {
                    int value = paint.Corner(block % 3 * 4 + i % 5, block / 3 * 4 + i / 5);
                    Assert.Equal(value switch { 0 => Top(file.Blocks[block], i), 1 => -1, _ => 1 + value }, Top(made[block], i));
                }
                // the original has grass everywhere below, so nothing of the file's own differs on two sides of an edge
                for (float at = 0.25f; at < 4; at += 0.5f)
                {
                    if (block % 3 < 2)
                        AssertAlike(Seen(made[block], 4, at), Seen(made[block + 1], 0, at));
                    if (block < 6)
                        AssertAlike(Seen(made[block], at, 4), Seen(made[block + 3], at, 0));
                }
            }
        }
        var back = CornerPaint.Set(paint, Enumerable.Range(0, 13 * 13), GroundPaint.NotPainted);
        Assert.True(back.IsEmpty);
        for (int i = 0; i < 9; i++)
            Assert.Same(file.Blocks[i], CornerPaint.Block(file.Blocks[i], back, i % 3, i / 3, _ => 0));

        void AssertAlike(float[] a, float[] b) => Assert.All(a.Zip(b), p => Assert.Equal(p.First, p.Second, step));
    }

    /// <summary>
    /// What is seen of nothing must be the same on both sides. Of the textures one below another can differ a little: see above.
    /// </summary>
    [Fact]
    public void Textures_on_empty_ground_end_alike_in_two_blocks()
    {
        using var fixture = new PaintFixture("blend", TinyClient.Blended(3, 3, [("ani/ty.ani", "Puzzle0")], (_, _, _) => false));
        var random = new Random(5);
        var paint = fixture.With(PaintFixture.Grass, PaintFixture.Earth, PaintFixture.Road);
        for (int stroke = 0; stroke < 100; stroke++)
        {
            paint = new PaintStroke(paint, fixture.Pixels, random.Next(-1, 3), random.Next(20, 300), 50, 100, true)
                .To(random.Next(768), random.Next(768));
            float Clear(int column, int row, float u, float v) => Seen(CornerPaint.Block([], paint, column, row, s => (ushort)s), u, v)[8];
            for (int line = 0; line < 3; line++)
                for (int side = 0; side < 2; side++)
                    for (float at = 0.25f; at < 4; at += 0.5f)
                    {
                        Assert.Equal(Clear(side, line, 4, at), Clear(side + 1, line, 0, at), 0.001f);
                        Assert.Equal(Clear(line, side, at, 4), Clear(line, side + 1, at, 0), 0.001f);
                    }
        }
    }

    [Fact]
    public void Nothing_old_shows_between_two_painted_corners()
    {
        using var fixture = new PaintFixture("blend");
        var file = (PaintedGround)fixture.Ground.File;
        // earth and road side by side over the whole block and one more corner around it
        var paint = fixture.With(PaintFixture.Earth, PaintFixture.Road);
        paint = CornerPaint.Set(paint, Enumerable.Range(0, 169).Where(c => c % 13 < 6), 2);
        paint = CornerPaint.Set(paint, Enumerable.Range(0, 169).Where(c => c % 13 >= 6), 3);
        var parts = CornerPaint.Block(file.Blocks[4], paint, 1, 1, s => (ushort)(3 + s));
        Assert.Equal([3, 4], parts.Select(p => (int)p.Texture));
        for (float v = 0; v <= 4; v += 0.25f)
            for (float u = 0; u <= 4; u += 0.25f)
                Assert.Equal(1, Seen(parts, u, v)[3] + Seen(parts, u, v)[4], 0.001f);
    }

    [Fact]
    public void A_square_is_two_triangles()
    {
        const uint upperLeft = 1, lowerRight = 1 << 6, upperRight = 2;
        Assert.Equal((1, 0.5f, 0, 0),
            (CornerPaint.Share(upperLeft, 0, 0), CornerPaint.Share(upperLeft, 0.25f, 0.25f), CornerPaint.Share(upperLeft, 0.5f, 0.5f),
            CornerPaint.Share(upperLeft, 0.9f, 0.9f)));
        Assert.Equal((0, 0.5f, 1), (CornerPaint.Share(lowerRight, 0.5f, 0.5f), CornerPaint.Share(lowerRight, 0.75f, 0.75f),
            CornerPaint.Share(lowerRight, 1, 1)));
        Assert.Equal(0.5f, CornerPaint.Share(upperRight, 0.5f, 0.5f)); // on the cut from lower left to upper right
        for (int i = 0; i < 100; i++)
            Assert.Equal(1, CornerPaint.Share((1 << 25) - 1, i % 10 * 0.44f, i / 10 * 0.44f), 0.0001f);
        Assert.Equal(1, CornerPaint.Share(1u << 24, 4, 4));
    }

    [Fact]
    public void The_first_part_is_seen_wherever_any_is()
    {
        Assert.Equal(0b1110u, CornerPaint.FirstBits([new(5, 0b0010), new(6, 0b0100), new(7, 0b1000)]));
        Assert.Equal(0u, CornerPaint.FirstBits([]));
        Assert.Equal(1u, CornerPaint.FirstBits([new(5, 0xFE000001)])); // only 25 bits are corners
    }

    [Fact]
    public void A_fast_hand_takes_the_corners_of_a_slow_one()
    {
        using var fixture = new PaintFixture("blend");
        var random = new Random(4);
        for (int i = 0; i < 100; i++)
        {
            double width = random.Next(1, 400), x = random.Next(-50, 800), y = random.Next(-50, 800), toX = random.Next(-50, 800),
                toY = random.Next(-50, 800);
            var fast = CornerPaint.Under(fixture.Ground, (x, y), toX, toY, width).ToHashSet();
            var slow = new HashSet<(int, int)>();
            int steps = (int)Math.Max(1, Math.Max(Math.Abs(toX - x), Math.Abs(toY - y)));
            for (int s = 0; s <= steps; s++)
                slow.UnionWith(CornerPaint.Under(fixture.Ground, null, x + (toX - x) * s / steps, y + (toY - y) * s / steps, width));
            Assert.Subset(fast, slow);
            Assert.True(fast.Count - slow.Count <= 1 + fast.Count / 20, $"{fast.Count} and {slow.Count}");
            Assert.All(fast, c => Assert.True(c is { X: >= 0 and <= 12, Y: >= 0 and <= 12 }));
        }
    }

    [Fact]
    public void A_brush_takes_at_least_the_nearest_corner_and_none_beside_the_ground()
    {
        using var fixture = new PaintFixture("blend");
        Assert.Equal([(5, 3)], CornerPaint.Under(fixture.Ground, null, 330, 180, 2));
        // twice as wide as high
        Assert.Equal([(4, 4), (2, 5), (3, 5), (4, 5), (5, 5), (6, 5), (4, 6)], CornerPaint.Under(fixture.Ground, null, 256, 320, 257));
        Assert.Empty(CornerPaint.Under(fixture.Ground, null, -40, 100, 2));
        Assert.Empty(CornerPaint.Under(fixture.Ground, null, 768, 100, 2));
        using var mud = new PaintFixture("mud");
        Assert.Empty(CornerPaint.Under(mud.Ground, null, 300, 300, 200));
    }

    [Fact]
    public void Corners_take_the_pixel_paint_above_them_away()
    {
        using var fixture = new PaintFixture("blend");
        var paint = new PaintStroke(fixture.With(PaintFixture.Grass, PaintFixture.Road), fixture.Pixels, 0, 900, 0, 100,
            false).To(384, 384);
        Assert.Equal(255, PaintFixture.Share(paint, 0, 384, 384));
        var corners = new PaintStroke(paint, fixture.Pixels, 1, 300, 50, 100, true).To(384, 384);
        Assert.Equal(0, PaintFixture.Share(corners, 0, 384, 384));
        Assert.Equal(255, PaintFixture.Share(corners, 0, 384, 530));
        Assert.Equal(fixture.At(fixture.With(PaintFixture.Road), 384, 384)[3], fixture.At(corners, 384, 384)[3]);
        var road = fixture.At(PaintEdits.Area(fixture.With(PaintFixture.Road), fixture.Pixels, fixture.State.Places,
            new(-50, -50, 50, 50), 0, 0, 100, false, Stop), 384, 384);
        Assert.Equal(road, fixture.At(corners, 384, 384));
    }

    [Fact]
    public void Pictures_and_grounds_are_painted_on_pixels_instead()
    {
        using var fixture = new PaintFixture("blend");
        var paint = fixture.With(new(PaintKind.Picture, ["data/red.tga"], 0, 0, 768, 768), PaintFixture.Road, PaintSource.Hole);
        Assert.False(CornerPaint.Takes(paint, 0));
        Assert.True(CornerPaint.Takes(paint, 1) && CornerPaint.Takes(paint, 2) && CornerPaint.Takes(paint, -1));
        var painted = new PaintStroke(paint, fixture.Pixels, 0, 200, 0, 100, true).To(384, 384);
        Assert.Equal(255, PaintFixture.Share(painted, 0, 384, 384));
        Assert.True(painted.Corners == paint.Corners);
        using var mud = new PaintFixture("mud");
        Assert.False(CornerPaint.Takes(mud.None, -1));
    }

    [Fact]
    public void The_fine_brush_brings_the_original_back_over_painted_corners()
    {
        using var fixture = new PaintFixture("blend");
        var corners = new PaintStroke(fixture.With(PaintFixture.Road), fixture.Pixels, 0, 700, 50, 100, true).To(384, 384);
        Assert.NotEqual(fixture.At(null, 384, 384), fixture.At(corners, 384, 384));
        var back = new PaintStroke(corners, fixture.Pixels, -1, 300, 0, 100, false).To(384, 384);
        Assert.Equal(fixture.At(null, 384, 384), fixture.At(back, 384, 384));
        Assert.Equal(fixture.At(corners, 384, 500), fixture.At(back, 384, 500));
    }

    /// <summary>Where paint reaches into a hole, the first texture of the block goes further than in the original.</summary>
    [Fact]
    public void Flat_is_as_clear_beside_a_hole()
    {
        using var fixture = new PaintFixture("blend", TinyClient.Blended(1, 1, [("ani/ty.ani", "Puzzle0")], (x, _, _) => x < 2));
        var paint = new PaintStroke(fixture.With(PaintFixture.Road), fixture.Pixels, 0, 20, 50, 100, true).To(128, 128);
        byte[] was = fixture.Tile(paint, 0, 0), now = fixture.Tile(Flat(fixture, paint), 0, 0);
        Assert.InRange(was.Zip(now).Max(p => Math.Abs(p.First - p.Second)), 0, 4);
    }

    private static GroundPaint Flat(PaintFixture fixture, GroundPaint paint)
    {
        var file = (PaintedGround)fixture.Ground.File;
        var parts = Enumerable.Range(0, file.Blocks.Length)
            .Select(i => CornerPaint.Flat(paint, file, fixture.Files, i % file.Columns, i / file.Columns)).ToList();
        var flat = fixture.None with { Sources = [.. parts.SelectMany(p => p).Select(p => p.Source).Distinct()] };
        return flat.WithTiles([.. parts.Select((p, i) => (i % file.Columns, i / file.Columns,
            (PaintTile?)new PaintTile([.. p.Select(f => new PaintPart(flat.Sources.IndexOf(f.Source), f.Weight))])))]);
    }

    /// <summary>Weights only, without a corner, for a stamp on another map.</summary>
    [Fact]
    public void Flat_looks_the_same()
    {
        using var fixture = new PaintFixture("blend");
        var paint = new PaintStroke(fixture.With(PaintFixture.Road, PaintFixture.Earth, PaintSource.Hole), fixture.Pixels, 0, 300, 50, 100,
            true).To(300, 384);
        paint = new PaintStroke(paint, fixture.Pixels, 1, 200, 50, 100, true).To(460, 330);
        paint = new PaintStroke(paint, fixture.Pixels, 2, 130, 50, 100, true).To(384, 500);
        paint = new PaintStroke(paint, fixture.Pixels, 1, 100, 50, 60, false).To(300, 200);
        var flat = Flat(fixture, paint);
        // under a rim the original's own mix can't be told apart any more, so where it changes there the colour is a little off
        for (int i = 0; i < 9; i++)
        {
            byte[] was = fixture.Tile(paint, i % 3, i / 3), now = fixture.Tile(flat, i % 3, i / 3);
            int[] off = [.. was.Select((_, at) => Math.Abs(Seen(was, at) - Seen(now, at)))];
            Assert.InRange(off.Max(), 0, 20);
            Assert.InRange(off.Average(), 0, 0.6);
        }

        // as much of the colour as is there
        static int Seen(byte[] tile, int at) => at % 4 == 3 ? tile[at] : tile[at] * tile[at | 3] / 255;
    }
}
